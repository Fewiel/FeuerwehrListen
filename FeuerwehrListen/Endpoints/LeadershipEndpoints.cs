using FeuerwehrListen.Models;
using FeuerwehrListen.Repositories;
using FeuerwehrListen.Services;

namespace FeuerwehrListen.Endpoints;

/// <summary>
/// Fuehrungskreis: Aufgaben, Protokolle (Vorbereitung, Sitzung, Abschluss), Anwesenheit.
/// Grundschranke ist das Modul "leadership" (Middleware); hier zusaetzlich je Eintrag die
/// Kreis-Stufe: kleiner Kreis (2) sieht klein + gross, grosser Kreis (1) nur gross.
/// </summary>
public static class LeadershipEndpoints
{
    public static void MapLeadership(this WebApplication app)
    {
        var g = app.MapGroup("/client-api/leadership").RequireAuthorization().DisableAntiforgery();

        // Wer darf Aufgaben/Punkte uebernehmen? Mitglieder, die den Kreis sehen.
        g.MapGet("/members", async (int? circle, bool? all, MemberRepository members) =>
            Results.Json((all == true
                    ? (await members.GetActiveAsync()).OrderBy(m => m.LastName).ThenBy(m => m.FirstName).ToList()
                    : await members.GetLeadershipMembersAsync(LeadershipCircles.IsValid(circle ?? 0) ? circle!.Value : LeadershipCircles.Large))
                .Select(m => new { id = m.Id, name = $"{m.FirstName} {m.LastName}", circle = m.LeadershipCircle })));

        // ------------------------------------------------------------ Aufgaben
        g.MapGet("/tasks", async (HttpContext http, string? status, UserAccessService ua, LeadershipRepository repo, MemberRepository members) =>
        {
            var viewer = ua.Get(http)!;
            LeadershipTaskStatus? st = status switch { "done" => LeadershipTaskStatus.Erledigt, "all" => null, _ => LeadershipTaskStatus.Offen };
            var tasks = (await repo.GetTasksAsync(st)).Where(t => viewer.CanSeeCircle(t.Circle)).ToList();
            if (st == LeadershipTaskStatus.Erledigt) tasks = tasks.OrderByDescending(t => t.CompletedAt).Take(100).ToList();

            var names = await MemberNamesAsync(members);
            var items = await repo.GetItemsByIdsAsync(tasks.Where(t => t.SourceItemId != null).Select(t => t.SourceItemId!.Value).Distinct().ToList());
            var followUps = new Dictionary<int, LeadershipItem>();
            foreach (var t in tasks.Where(t => t.Status == LeadershipTaskStatus.Erledigt))
                if ((await repo.GetItemsBySourceTaskAsync(t.Id)).OrderByDescending(i => i.Id).FirstOrDefault() is LeadershipItem fu) followUps[t.Id] = fu;
            var protocolDates = await ProtocolDatesAsync(repo, http.RequestServices.GetRequiredService<CalendarRepository>());
            var projectTitles = (await repo.GetProjectsAsync()).Where(p => viewer.CanSeeCircle(p.Circle)).ToDictionary(p => p.Id, p => p.Title);

            return Results.Json(tasks.Select(t =>
            {
                var src = t.SourceItemId is int sid ? items.FirstOrDefault(i => i.Id == sid) : null;
                followUps.TryGetValue(t.Id, out var fu);
                return new
                {
                    id = t.Id,
                    title = t.Title,
                    description = t.Description,
                    circle = t.Circle,
                    assigneeId = t.AssigneeMemberId,
                    assignee = t.AssigneeMemberId is int a && names.TryGetValue(a, out var n) ? n : null,
                    mine = viewer.MemberId != null && t.AssigneeMemberId == viewer.MemberId,
                    due = t.DueDate,
                    overdue = t.Status == LeadershipTaskStatus.Offen && t.DueDate is DateTime d && d.Date < DateTime.Today,
                    done = t.Status == LeadershipTaskStatus.Erledigt,
                    status = t.Status.ToString(),
                    notes = t.Notes,
                    completedAt = t.CompletedAt,
                    projectId = t.ProjectId is int pr && projectTitles.ContainsKey(pr) ? pr : (int?)null,
                    project = t.ProjectId is int prj ? projectTitles.GetValueOrDefault(prj) : null,
                    origin = src == null ? "manuell angelegt"
                        : !viewer.CanSeeCircle(src.Circle) ? "aus einer Sitzung"
                        : $"{src.Title}{(src.ProtocolId is int pid && protocolDates.TryGetValue(pid, out var pd) ? $" · Sitzung {pd:dd.MM.}" : "")}",
                    followUp = fu == null ? null
                        : fu.ProtocolId is int fpid && protocolDates.TryGetValue(fpid, out var fd) ? $"Sitzung {fd:dd.MM.}" : "nächste Sitzung"
                };
            }));
        });

        g.MapPost("/tasks", async (HttpContext http, UserAccessService ua, LeadershipRepository repo, PushService push, TaskRequest r) =>
        {
            var viewer = ua.Get(http)!;
            if (string.IsNullOrWhiteSpace(r.Title)) return Results.BadRequest();
            // Aufgabe aus einem Projektpunkt gehoert automatisch zum Projekt.
            var sourceItem = r.SourceItemId is int srcId ? await repo.GetItemAsync(srcId) : null;
            var requested = r.ProjectId is int rp && rp > 0 ? rp : (int?)null;
            var project = (requested ?? sourceItem?.ProjectId) is int prjId ? await repo.GetProjectAsync(prjId) : null;
            // Ausdruecklich gewaehlt: muss sichtbar sein. Nur geerbt: sonst ohne Zuordnung anlegen.
            if (project != null && !viewer.CanSeeCircle(project.Circle)) project = null;
            if (requested != null && project == null) return Results.BadRequest();
            var circle = await ResolveCircleAsync(repo, r.Circle ?? project?.Circle, r.SourceItemId);
            if (!viewer.CanSeeCircle(circle)) return Results.Forbid();
            var t = new LeadershipTask
            {
                Circle = circle,
                Title = r.Title.Trim(),
                Description = r.Description?.Trim() ?? "",
                AssigneeMemberId = r.AssigneeMemberId,
                DueDate = r.DueDate?.Date,
                SourceItemId = r.SourceItemId,
                ProjectId = project?.Id,
                CreatedBy = DisplayName(http),
                CreatedAt = DateTime.Now
            };
            await repo.InsertTaskAsync(t);
            if (t.AssigneeMemberId is int a && a != ua.Get(http)!.MemberId)
                await push.SendToMemberAsync(a, "Neue Aufgabe für dich", t.Title + (t.DueDate is DateTime d ? $" (fällig {d:dd.MM.})" : ""), "/mein/aufgaben");
            return Results.Json(new { id = t.Id });
        });

        g.MapPut("/tasks/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, PushService push, TaskRequest r) =>
        {
            var viewer = ua.Get(http)!;
            var t = await repo.GetTaskAsync(id);
            if (t == null || !viewer.CanSeeCircle(t.Circle)) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(r.Title)) t.Title = r.Title.Trim();
            t.Description = r.Description?.Trim() ?? "";
            var newlyAssigned = r.AssigneeMemberId is int na && na != t.AssigneeMemberId && na != viewer.MemberId ? na : (int?)null;
            t.AssigneeMemberId = r.AssigneeMemberId;
            if (newlyAssigned is int nm) await push.SendToMemberAsync(nm, "Neue Aufgabe für dich", t.Title, "/mein/aufgaben");
            t.DueDate = r.DueDate?.Date;
            if (r.Circle is int c && LeadershipCircles.IsValid(c) && viewer.CanSeeCircle(c)) t.Circle = c;
            // Projekt: ohne Angabe unveraendert, 0 = Zuordnung loesen.
            if (r.ProjectId is int prj && prj > 0 && prj != t.ProjectId)
            {
                var project = await repo.GetProjectAsync(prj);
                if (project == null || !viewer.CanSeeCircle(project.Circle)) return Results.BadRequest();
                t.ProjectId = prj;
            }
            // Eine fuer den Bearbeiter unsichtbare Zuordnung bleibt stehen.
            else if (r.ProjectId == 0 && t.ProjectId is int current
                     && (await repo.GetProjectAsync(current) is not LeadershipProject old || viewer.CanSeeCircle(old.Circle)))
                t.ProjectId = null;
            await repo.UpdateTaskAsync(t);
            return Results.Ok();
        });

        // Erledigt -> wird automatisch Punkt der naechsten Sitzung des Kreises.
        g.MapPost("/tasks/{id:int}/done", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc) =>
        {
            var t = await repo.GetTaskAsync(id);
            if (t == null || !ua.Get(http)!.CanSeeCircle(t.Circle)) return Results.NotFound();
            await svc.CompleteTaskAsync(t);
            return Results.Ok();
        });

        // Aus einer laufenden Aufgabe einen Tagespunkt fuer die naechste Sitzung des Kreises machen.
        g.MapPost("/tasks/{id:int}/to-agenda", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc, NoteRequest r) =>
        {
            var t = await repo.GetTaskAsync(id);
            if (t == null || !ua.Get(http)!.CanSeeCircle(t.Circle)) return Results.NotFound();
            var item = await svc.ScheduleForNextMeetingAsync(t.Circle, t.Title, t.AssigneeMemberId, t.Id, r.Note?.Trim() ?? t.Notes);
            return Results.Json(new { ok = true, scheduled = item.ProtocolId != null });
        });

        g.MapPost("/tasks/{id:int}/reopen", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo) =>
        {
            var t = await repo.GetTaskAsync(id);
            if (t == null || !ua.Get(http)!.CanSeeCircle(t.Circle)) return Results.NotFound();
            t.Status = LeadershipTaskStatus.Offen;
            t.CompletedAt = null;
            await repo.UpdateTaskAsync(t);
            return Results.Ok();
        });

        g.MapDelete("/tasks/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo) =>
        {
            var t = await repo.GetTaskAsync(id);
            if (t == null || !ua.Get(http)!.CanSeeCircle(t.Circle)) return Results.NotFound();
            await repo.DeleteTaskAsync(id);
            return Results.Ok();
        });

        // ------------------------------------------------------------ Protokolle
        g.MapGet("/protocols", async (HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc, CalendarRepository calendar) =>
        {
            var viewer = ua.Get(http)!;
            await svc.EnsureProtocolsInRangeAsync(DateTime.Now.AddDays(-1), DateTime.Now.AddDays(120));
            var result = new List<(DateTime Start, object Dto)>();
            foreach (var p in (await repo.GetProtocolsAsync()).Where(p => viewer.CanSeeCircle(p.Circle)))
            {
                var e = await calendar.GetEventAsync(p.CalendarEventId);
                if (e == null || (e.Status == CalendarEventStatus.Storniert && p.Status == LeadershipProtocolStatus.Vorbereitung)) continue;
                result.Add((e.StartTime, new
                {
                    id = p.Id, title = e.Title, start = e.StartTime, location = e.Location,
                    circle = p.Circle, circleLabel = LeadershipCircles.Label(p.Circle),
                    status = p.Status.ToString(), items = (await repo.GetItemsAsync(p.Id)).Count
                }));
            }
            var now = DateTime.Now.AddHours(-6);
            return Results.Json(new
            {
                upcoming = result.Where(x => x.Start >= now).OrderBy(x => x.Start).Select(x => x.Dto),
                past = result.Where(x => x.Start < now).OrderByDescending(x => x.Start).Take(50).Select(x => x.Dto)
            });
        });

        g.MapGet("/protocols/by-event/{eventId:int}", async (int eventId, HttpContext http, UserAccessService ua, CalendarRepository calendar, LeadershipService svc) =>
        {
            var e = await calendar.GetEventAsync(eventId);
            if (e == null || e.Type != CalendarEventType.Fuehrungskreis || !ua.Get(http)!.CanSeeCircle(LeadershipService.CircleOf(e))) return Results.NotFound();
            var p = await svc.EnsureProtocolAsync(e);
            return Results.Json(new { id = p.Id });
        });

        g.MapGet("/protocols/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo,
            LeadershipService svc, CalendarRepository calendar, MemberRepository members) =>
        {
            var viewer = ua.Get(http)!;
            var p = await repo.GetProtocolAsync(id);
            if (p == null || !viewer.CanSeeCircle(p.Circle)) return Results.NotFound();
            var e = await calendar.GetEventAsync(p.CalendarEventId);
            var items = await repo.GetItemsAsync(p.Id);
            var tasks = await repo.GetTasksForItemsAsync(items.Select(i => i.Id).ToList());
            var names = await MemberNamesAsync(members);
            string? Name(int? mid) => mid is int m && names.TryGetValue(m, out var n) ? n : null;

            // Fuer "Aus Aufgaben uebernehmen": offene Aufgaben, die dieser Kreis sehen darf und
            // die hier noch nicht als Punkt stehen.
            var linkedTaskIds = items.Where(i => i.SourceTaskId != null).Select(i => i.SourceTaskId!.Value).ToHashSet();
            var openTasks = (await repo.GetTasksAsync(LeadershipTaskStatus.Offen))
                .Where(t => t.Circle <= p.Circle && viewer.CanSeeCircle(t.Circle) && !linkedTaskIds.Contains(t.Id));

            var attendance = p.Status == LeadershipProtocolStatus.Vorbereitung ? null
                : (await svc.GetAttendanceAsync(p)).Select(a => new
                {
                    memberId = a.Member.Id, name = $"{a.Member.FirstName} {a.Member.LastName}", state = (int)a.State
                });

            var canManage = viewer.IsAdmin || (viewer.MemberId != null && viewer.MemberId == p.KeeperMemberId);
            // Themen/Bereiche, die in dieser Sitzung nutzbar sind: Kreis <= Sitzungskreis (klein sieht auch gross).
            var allTopics = await repo.GetTopicsAsync();
            var topicTitle = allTopics.ToDictionary(t => t.Id, t => t.Title);
            var allProjects = (await repo.GetProjectsAsync()).Where(x => viewer.CanSeeCircle(x.Circle)).ToDictionary(x => x.Id);
            var attachedProjects = items.Where(i => i.ProjectId != null && i.Status != LeadershipItemStatus.Abgelehnt)
                .Select(i => i.ProjectId!.Value).ToHashSet();
            var closed = p.Status == LeadershipProtocolStatus.Abgeschlossen;
            return Results.Json(new
            {
                id = p.Id,
                eventId = p.CalendarEventId,
                keeperId = p.KeeperMemberId,
                keeper = Name(p.KeeperMemberId),
                canManage = canManage && p.Status != LeadershipProtocolStatus.Abgeschlossen,
                title = e?.Title,
                start = e?.StartTime,
                location = e?.Location,
                minutesBefore = e?.MinutesBeforeEvent,
                circle = p.Circle,
                circleLabel = LeadershipCircles.Label(p.Circle),
                status = p.Status.ToString(),
                startedAt = p.StartedAt,
                closedAt = p.ClosedAt,
                closedBy = p.ClosedBy,
                canEdit = p.Status != LeadershipProtocolStatus.Abgeschlossen || viewer.IsAdmin,
                items = items.Select(i => new
                {
                    id = i.Id, title = i.Title, ownerId = i.OwnerMemberId, owner = Name(i.OwnerMemberId),
                    notes = i.Notes, decision = i.Decision, status = i.Status.ToString(), section = i.Section,
                    topicId = i.TopicId, topic = i.TopicId is int ti ? topicTitle.GetValueOrDefault(ti) : null,
                    areaId = i.AreaId, area = i.AreaId is int ai ? topicTitle.GetValueOrDefault(ai) : null,
                    fromTask = i.SourceTaskId != null,
                    projectId = i.ProjectId is int pr0 && allProjects.ContainsKey(pr0) ? pr0 : (int?)null,
                    project = i.ProjectId is int pri && allProjects.TryGetValue(pri, out var pr) ? pr.Title : null,
                    projectStatus = !closed && i.ProjectId is int prs && allProjects.TryGetValue(prs, out var ps) ? ps.Status.ToString() : null,
                    fixedItem = i.SortOrder == 10 || i.SortOrder == 10000,
                    tasks = tasks.Where(t => t.SourceItemId == i.Id && viewer.CanSeeCircle(t.Circle)).Select(t => new
                    {
                        id = t.Id, title = t.Title, assignee = Name(t.AssigneeMemberId), due = t.DueDate,
                        done = t.Status == LeadershipTaskStatus.Erledigt
                    })
                }),
                topics = allTopics.Where(t => !t.IsArchived && t.Circle <= p.Circle && viewer.CanSeeCircle(t.Circle))
                    .Select(t => new { id = t.Id, title = t.Title, kind = t.Kind, circle = t.Circle }),
                // Fuer "Projekt anhaengen": nicht abgeschlossene Projekte, die diese Sitzung sehen darf.
                projects = allProjects.Values.Where(x => x.Status != LeadershipProjectStatus.Abgeschlossen && x.Circle <= p.Circle
                        && viewer.CanSeeCircle(x.Circle) && !attachedProjects.Contains(x.Id))
                    .OrderBy(x => x.Title).Select(x => new { id = x.Id, title = x.Title, status = x.Status.ToString(), owner = Name(x.OwnerMemberId), due = x.DueDate,
                        overdue = x.DueDate is DateTime pd && pd.Date < DateTime.Today }),
                openTasks = openTasks.Select(t => new { id = t.Id, title = t.Title, assignee = Name(t.AssigneeMemberId), due = t.DueDate,
                    overdue = t.DueDate is DateTime d && d.Date < DateTime.Today }),
                attendance
            });
        });

        // Admin: Protokoll endgueltig loeschen - samt Kalendertermin (sonst wuerde es neu angelegt).
        g.MapDelete("/protocols/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, CalendarRepository calendar) =>
        {
            if (!http.User.IsInRole("Admin")) return Results.Forbid();
            var p = await repo.GetProtocolAsync(id);
            if (p == null) return Results.NotFound();
            await repo.DeleteProtocolAsync(p);
            await calendar.DeleteEventAsync(p.CalendarEventId);
            return Results.Ok();
        });

        // ------------------------------------------------ Themenbereiche / Bereiche
        // Suche ueber alles, was der Kreis sehen darf: Protokolle (auch alte), Punkte/Infos/Beschluesse,
        // Themenbereiche und Bereiche (auch archivierte) sowie Aufgaben (auch erledigte).
        g.MapGet("/search", async (string? q, HttpContext http, UserAccessService ua, LeadershipRepository repo, CalendarRepository calendar,
            FeuerwehrListen.Data.AppDbConnection db) =>
        {
            var viewer = ua.Get(http)!;
            var term = (q ?? "").Trim();
            if (term.Length < 2) return Results.Json(new { results = Array.Empty<object>() });
            bool Hit(string? s) => !string.IsNullOrEmpty(s) && s.Contains(term, StringComparison.CurrentCultureIgnoreCase);
            string Snip(params string?[] texts)
            {
                foreach (var t in texts)
                {
                    if (!Hit(t)) continue;
                    var flat = System.Text.RegularExpressions.Regex.Replace(t!, @"\s+", " ");
                    var i = flat.IndexOf(term, StringComparison.CurrentCultureIgnoreCase);
                    var from = Math.Max(0, i - 60); var len = Math.Min(flat.Length - from, term.Length + 140);
                    return (from > 0 ? "…" : "") + flat.Substring(from, len) + (from + len < flat.Length ? "…" : "");
                }
                return "";
            }

            var protocols = (await repo.GetProtocolsAsync()).Where(p => viewer.CanSeeCircle(p.Circle)).ToList();
            var events = new Dictionary<int, CalendarEvent>();
            foreach (var p in protocols)
                if (await calendar.GetEventAsync(p.CalendarEventId) is CalendarEvent e) events[p.Id] = e;
            var topics = (await repo.GetTopicsAsync()).Where(t => viewer.CanSeeCircle(t.Circle)).ToDictionary(t => t.Id);
            var results = new List<(DateTime Sort, object Dto)>();

            foreach (var p in protocols)
            {
                if (!events.TryGetValue(p.Id, out var e) || !(Hit(e.Title) || Hit(e.Location) || Hit(e.Description))) continue;
                results.Add((e.StartTime, new { kind = "protocol", kindLabel = "Protokoll", title = e.Title, snippet = Snip(e.Description, e.Location),
                    date = e.StartTime, circleLabel = LeadershipCircles.Label(p.Circle), href = $"/fuehrungskreis/protokoll/{p.Id}", archived = false, context = (string?)null }));
            }

            var items = (await LinqToDB.AsyncExtensions.ToListAsync(db.LeadershipItems)).Where(i => viewer.CanSeeCircle(i.Circle))
                .Where(i => Hit(i.Title) || Hit(i.Notes) || Hit(i.Decision)).ToList();
            foreach (var i in items)
            {
                LeadershipProtocol? proto = i.ProtocolId is int pid ? protocols.FirstOrDefault(p => p.Id == pid) : null;
                if (i.ProtocolId != null && proto == null) continue;
                var e = proto != null && events.TryGetValue(proto.Id, out var ev) ? ev : null;
                var topic = i.TopicId is int ti && topics.TryGetValue(ti, out var tt) ? tt : i.AreaId is int ai && topics.TryGetValue(ai, out var at) ? at : null;
                var section = i.Section == LeadershipItem.SectionInfo ? "Information" : i.Section == LeadershipItem.SectionAreas ? "Aus den Bereichen" : "Tagesordnung";
                var ctx = string.Join(" · ", new[] { e != null ? $"{e.Title} am {e.StartTime:dd.MM.yyyy}" : "wartet auf nächste Sitzung", topic?.Title,
                    i.Status == LeadershipItemStatus.Abgelehnt ? "abgelehnt" : null }.Where(x => !string.IsNullOrEmpty(x)));
                results.Add((e?.StartTime ?? i.CreatedAt, new { kind = "item", kindLabel = section, title = i.Title, snippet = Snip(i.Decision, i.Notes, i.Title),
                    date = e?.StartTime ?? i.CreatedAt, circleLabel = LeadershipCircles.Label(i.Circle),
                    href = proto != null ? $"/fuehrungskreis/protokoll/{proto.Id}" : topic != null ? $"/fuehrungskreis/themen?open={topic.Id}" : (string?)null,
                    archived = topic?.IsArchived ?? false, context = (string?)ctx }));
            }

            foreach (var t in topics.Values.Where(t => Hit(t.Title)))
                results.Add((t.CreatedAt, new { kind = "topic", kindLabel = t.Kind == LeadershipTopic.KindArea ? "Bereich" : "Themenbereich", title = t.Title, snippet = "",
                    date = t.CreatedAt, circleLabel = LeadershipCircles.Label(t.Circle), href = $"/fuehrungskreis/themen?open={t.Id}", archived = t.IsArchived, context = (string?)null }));

            foreach (var x in (await repo.GetProjectsAsync()).Where(x => viewer.CanSeeCircle(x.Circle) && (Hit(x.Title) || Hit(x.Description))))
                results.Add((x.CreatedAt, new { kind = "project", kindLabel = "Projekt", title = x.Title, snippet = Snip(x.Description),
                    date = x.CreatedAt, circleLabel = LeadershipCircles.Label(x.Circle), href = $"/fuehrungskreis/projekte?open={x.Id}",
                    archived = x.Status == LeadershipProjectStatus.Abgeschlossen, context = (string?)LeadershipProject.StatusLabel(x.Status) }));

            foreach (var t in (await repo.GetTasksAsync()).Where(t => viewer.CanSeeCircle(t.Circle) && (Hit(t.Title) || Hit(t.Description) || Hit(t.Notes))))
                results.Add((t.CreatedAt, new { kind = "task", kindLabel = "Aufgabe", title = t.Title, snippet = Snip(t.Description, t.Notes),
                    date = t.CreatedAt, circleLabel = LeadershipCircles.Label(t.Circle), href = "/fuehrungskreis/aufgaben",
                    archived = t.Status == LeadershipTaskStatus.Erledigt, context = (string?)(t.Status == LeadershipTaskStatus.Erledigt ? "erledigt" : null) }));

            return Results.Json(new { results = results.OrderByDescending(r => r.Sort).Take(150).Select(r => r.Dto) });
        });

        // ------------------------------------------------------------ Projekte
        g.MapGet("/projects", async (HttpContext http, UserAccessService ua, LeadershipRepository repo, CalendarRepository calendar, MemberRepository members) =>
        {
            var viewer = ua.Get(http)!;
            var names = await MemberNamesAsync(members);
            string? Name(int? mid) => mid is int m && names.TryGetValue(m, out var n) ? n : null;
            var protocolDates = await ProtocolDatesAsync(repo, calendar);
            var result = new List<object>();
            // Punkte und Aufgaben zaehlen mit ihrem eigenen Kreis: ein Projekt des grossen Kreises
            // kann auch im kleinen besprochen werden, dessen Inhalte bleiben dort.
            var allEntries = (await repo.GetProjectItemsAsync())
                .Where(e => e.Status != LeadershipItemStatus.Abgelehnt && viewer.CanSeeCircle(e.Circle)).ToLookup(e => e.ProjectId!.Value);
            var allTasks = (await repo.GetProjectTasksAsync()).Where(t => viewer.CanSeeCircle(t.Circle)).ToLookup(t => t.ProjectId!.Value);
            foreach (var x in (await repo.GetProjectsAsync()).Where(x => viewer.CanSeeCircle(x.Circle)))
            {
                var entries = allEntries[x.Id];
                var tasks = allTasks[x.Id];
                result.Add(new
                {
                    id = x.Id, title = x.Title, description = x.Description, circle = x.Circle, circleLabel = LeadershipCircles.Label(x.Circle),
                    status = x.Status.ToString(), ownerId = x.OwnerMemberId, owner = Name(x.OwnerMemberId), due = x.DueDate,
                    overdue = x.Status != LeadershipProjectStatus.Abgeschlossen && x.DueDate is DateTime d && d.Date < DateTime.Today,
                    completedAt = x.CompletedAt, createdBy = x.CreatedBy, createdAt = x.CreatedAt,
                    entries = entries.Select(e => new
                    {
                        id = e.Id, notes = e.Notes, decision = e.Decision, status = e.Status.ToString(), protocolId = e.ProtocolId,
                        meeting = e.ProtocolId is int pid && protocolDates.TryGetValue(pid, out var md) ? md : (DateTime?)null
                    }).OrderByDescending(e => e.meeting ?? DateTime.MaxValue),
                    tasks = tasks.Select(t => new
                    {
                        id = t.Id, title = t.Title, assignee = Name(t.AssigneeMemberId), due = t.DueDate, done = t.Status == LeadershipTaskStatus.Erledigt,
                        overdue = t.Status != LeadershipTaskStatus.Erledigt && t.DueDate is DateTime td && td.Date < DateTime.Today
                    })
                });
            }
            return Results.Json(result);
        });

        g.MapPost("/projects", async (HttpContext http, UserAccessService ua, LeadershipRepository repo, ProjectRequest r) =>
        {
            var circle = LeadershipCircles.IsValid(r.Circle ?? 0) ? r.Circle!.Value : LeadershipCircles.Large;
            if (string.IsNullOrWhiteSpace(r.Title) || !ua.Get(http)!.CanSeeCircle(circle)) return Results.BadRequest();
            var x = new LeadershipProject
            {
                Circle = circle, Title = r.Title.Trim(), Description = r.Description?.Trim() ?? "", OwnerMemberId = r.OwnerMemberId,
                DueDate = r.DueDate?.Date, CreatedBy = DisplayName(http), CreatedAt = DateTime.Now
            };
            ApplyProjectStatus(x, r.Status);
            await repo.InsertProjectAsync(x);
            return Results.Json(new { id = x.Id });
        });

        g.MapPut("/projects/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, ProjectRequest r) =>
        {
            var viewer = ua.Get(http)!;
            var x = await repo.GetProjectAsync(id);
            if (x == null || !viewer.CanSeeCircle(x.Circle)) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(r.Title)) x.Title = r.Title.Trim();
            x.Description = r.Description?.Trim() ?? "";
            x.OwnerMemberId = r.OwnerMemberId;
            x.DueDate = r.DueDate?.Date;
            if (r.Circle is int c && LeadershipCircles.IsValid(c) && viewer.CanSeeCircle(c)) x.Circle = c;
            ApplyProjectStatus(x, r.Status);
            await repo.UpdateProjectAsync(x);
            await repo.RaiseBacklogCircleAsync(x.Id, x.Circle);
            return Results.Ok();
        });

        g.MapDelete("/projects/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo) =>
        {
            var x = await repo.GetProjectAsync(id);
            if (x == null || !ua.Get(http)!.CanSeeCircle(x.Circle)) return Results.NotFound();
            await repo.DeleteProjectAsync(id);
            return Results.Ok();
        });

        // Projekt an die naechste Sitzung seines Kreises anhaengen (ohne Sitzung: vormerken).
        g.MapPost("/projects/{id:int}/to-agenda", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc) =>
        {
            var x = await repo.GetProjectAsync(id);
            if (x == null || !ua.Get(http)!.CanSeeCircle(x.Circle)) return Results.NotFound();
            if (x.Status == LeadershipProjectStatus.Abgeschlossen) return Results.BadRequest();
            if (await svc.NextPreparingProtocolAsync(x.Circle) is LeadershipProtocol next)
            {
                await svc.AttachProjectAsync(next, x);
                return Results.Json(new { ok = true, scheduled = true });
            }
            // Schon vorgemerkt? Dann keinen zweiten Punkt anlegen.
            if ((await repo.GetBacklogAsync(x.Circle)).All(i => i.ProjectId != x.Id))
                await svc.ScheduleForNextMeetingAsync(x.Circle, x.Title, x.OwnerMemberId, null, projectId: x.Id);
            return Results.Json(new { ok = true, scheduled = false });
        });

        g.MapGet("/topics", async (HttpContext http, UserAccessService ua, LeadershipRepository repo, CalendarRepository calendar) =>
        {
            var viewer = ua.Get(http)!;
            var protocolDates = await ProtocolDatesAsync(repo, calendar);
            var result = new List<object>();
            foreach (var t in (await repo.GetTopicsAsync()).Where(t => viewer.CanSeeCircle(t.Circle)))
            {
                var entries = await repo.GetItemsForTopicAsync(t.Id);
                result.Add(new
                {
                    id = t.Id, title = t.Title, kind = t.Kind, circle = t.Circle, circleLabel = LeadershipCircles.Label(t.Circle), isArchived = t.IsArchived,
                    entries = entries.Where(e => e.Status != LeadershipItemStatus.Abgelehnt && viewer.CanSeeCircle(e.Circle)).Select(e => new
                    {
                        id = e.Id, title = e.Title, notes = e.Notes, createdAt = e.CreatedAt,
                        topic = e.TopicId is int ti && ti != t.Id ? (int?)ti : null,
                        meeting = e.ProtocolId is int pid && protocolDates.TryGetValue(pid, out var d) ? d : (DateTime?)null
                    })
                });
            }
            return Results.Json(result);
        });

        g.MapPost("/topics", async (HttpContext http, UserAccessService ua, LeadershipRepository repo, TopicRequest r) =>
        {
            var circle = LeadershipCircles.IsValid(r.Circle ?? 0) ? r.Circle!.Value : LeadershipCircles.Large;
            if (string.IsNullOrWhiteSpace(r.Title) || !ua.Get(http)!.CanSeeCircle(circle)) return Results.BadRequest();
            var t = new LeadershipTopic { Title = r.Title.Trim(), Circle = circle, Kind = r.Kind == LeadershipTopic.KindArea ? LeadershipTopic.KindArea : LeadershipTopic.KindTopic, CreatedAt = DateTime.Now };
            await repo.InsertTopicAsync(t);
            return Results.Json(new { id = t.Id });
        });

        g.MapPut("/topics/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, TopicRequest r) =>
        {
            var t = await repo.GetTopicAsync(id);
            if (t == null || !ua.Get(http)!.CanSeeCircle(t.Circle)) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(r.Title)) t.Title = r.Title.Trim();
            if (r.IsArchived is bool a) t.IsArchived = a;
            await repo.UpdateTopicAsync(t);
            return Results.Ok();
        });

        // In ein Thema/einen Bereich schreiben: landet als Punkt in der naechsten Sitzung des Kreises.
        g.MapPost("/topics/{id:int}/entries", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc, TopicEntryRequest r) =>
        {
            var viewer = ua.Get(http)!;
            var t = await repo.GetTopicAsync(id);
            if (t == null || !viewer.CanSeeCircle(t.Circle) || string.IsNullOrWhiteSpace(r.Title)) return Results.BadRequest();
            var isArea = t.Kind == LeadershipTopic.KindArea;
            var item = await svc.ScheduleForNextMeetingAsync(t.Circle, r.Title.Trim(), viewer.MemberId, null, r.Notes?.Trim() ?? "",
                isArea ? LeadershipItem.SectionAreas : LeadershipItem.SectionInfo, isArea ? r.TopicId : t.Id, isArea ? t.Id : null);
            return Results.Json(new { ok = true, scheduled = item.ProtocolId != null });
        });

        // Kleiner -> grosser Kreis: ausgewaehlte Info in die naechste Sitzung des grossen Kreises mitnehmen.
        g.MapPost("/items/{id:int}/forward", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc) =>
        {
            var viewer = ua.Get(http)!;
            var it = await repo.GetItemAsync(id);
            if (it == null || it.Circle != LeadershipCircles.Small || !viewer.CanSeeCircle(LeadershipCircles.Small)) return Results.NotFound();
            // Themen des kleinen Kreises sieht der grosse nicht -> Thema in den Titel, Verknuepfung nur bei grossen Themen.
            var topic = it.TopicId is int ti ? await repo.GetTopicAsync(ti) : null;
            var keepTopic = topic != null && topic.Circle == LeadershipCircles.Large;
            var title = topic != null && !keepTopic ? $"{topic.Title}: {it.Title}" : it.Title;
            var section = it.Section == LeadershipItem.SectionAgenda ? LeadershipItem.SectionInfo : it.Section;
            var item = await svc.ScheduleForNextMeetingAsync(LeadershipCircles.Large, title, it.OwnerMemberId, null,
                (it.Notes ?? "") + "\n(aus dem kleinen Führungskreis)", section, keepTopic ? topic!.Id : null, null);
            return Results.Json(new { ok = true, scheduled = item.ProtocolId != null });
        });

        g.MapPut("/protocols/{id:int}/keeper", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, KeeperRequest r) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            if (p == null) return Results.NotFound();
            var viewer = ua.Get(http)!;
            // Erstmals setzen darf jeder im Kreis, aendern nur Protokollfuehrung/Admin.
            if (p.KeeperMemberId != null && !viewer.IsAdmin && viewer.MemberId != p.KeeperMemberId) return Results.Forbid();
            p.KeeperMemberId = r.MemberId;
            await repo.UpdateProtocolAsync(p);
            return Results.Ok();
        });

        g.MapPost("/protocols/{id:int}/send-agenda", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            if (p == null) return Results.NotFound();
            var (mailed, recipients) = await svc.SendAgendaAsync(p);
            return Results.Json(new { mailed, recipients });
        });

        g.MapPost("/protocols/{id:int}/items", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc, ItemRequest r) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            if (p == null) return Results.NotFound();
            if (string.IsNullOrWhiteSpace(r.Title)) return Results.BadRequest();
            var section = r.Section is LeadershipItem.SectionInfo or LeadershipItem.SectionAreas ? r.Section.Value : LeadershipItem.SectionAgenda;
            // Infos/Bereiche: ohne Angabe ist der Einreichende verantwortlich.
            var owner = r.OwnerMemberId ?? (section != LeadershipItem.SectionAgenda ? ua.Get(http)!.MemberId : null);
            var item = new LeadershipItem
            {
                ProtocolId = p.Id, Circle = p.Circle, Title = r.Title.Trim(), OwnerMemberId = owner, Section = section,
                TopicId = section == LeadershipItem.SectionAgenda ? null : r.TopicId,
                AreaId = section == LeadershipItem.SectionAreas ? r.AreaId : null,
                Notes = r.Notes?.Trim() ?? "",
                SortOrder = section == LeadershipItem.SectionAgenda ? await svc.SortOrderBeforeMiscAsync(p.Id) : 0,
                CreatedAt = DateTime.Now
            };
            await repo.InsertItemAsync(item);
            return Results.Json(new { id = item.Id });
        });

        g.MapPost("/protocols/{id:int}/items/from-task/{taskId:int}", async (int id, int taskId, HttpContext http, UserAccessService ua,
            LeadershipRepository repo, LeadershipService svc) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            var t = await repo.GetTaskAsync(taskId);
            if (p == null || t == null || !ua.Get(http)!.CanSeeCircle(t.Circle)) return Results.NotFound();
            var item = new LeadershipItem
            {
                ProtocolId = p.Id, Circle = p.Circle, Title = t.Title, OwnerMemberId = t.AssigneeMemberId, SourceTaskId = t.Id,
                SortOrder = await svc.SortOrderBeforeMiscAsync(p.Id), CreatedAt = DateTime.Now
            };
            await repo.InsertItemAsync(item);
            return Results.Json(new { id = item.Id });
        });

        // Projekt anhaengen: sein Stand wird als Punkt dieser Sitzung besprochen.
        g.MapPost("/protocols/{id:int}/items/from-project/{projectId:int}", async (int id, int projectId, HttpContext http, UserAccessService ua,
            LeadershipRepository repo, LeadershipService svc) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            var project = await repo.GetProjectAsync(projectId);
            if (p == null || project == null || !ua.Get(http)!.CanSeeCircle(project.Circle) || project.Circle > p.Circle) return Results.NotFound();
            if (project.Status == LeadershipProjectStatus.Abgeschlossen) return Results.BadRequest();
            var item = await svc.AttachProjectAsync(p, project);
            return Results.Json(new { id = item.Id });
        });

        g.MapPut("/items/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, ItemRequest r) =>
        {
            var item = await repo.GetItemAsync(id);
            if (item?.ProtocolId is not int pid || await EditableProtocolAsync(pid, http, ua, repo) == null) return Results.NotFound();
            if (!string.IsNullOrWhiteSpace(r.Title)) item.Title = r.Title.Trim();
            item.OwnerMemberId = r.OwnerMemberId;
            if (r.Notes != null) item.Notes = r.Notes;
            if (r.Decision != null) item.Decision = r.Decision.Trim();
            if (Enum.TryParse<LeadershipItemStatus>(r.Status, true, out var st))
            {
                // Ablehnen (und wieder zulassen) nur durch die Protokollfuehrung bzw. Admin.
                var involvesReject = st == LeadershipItemStatus.Abgelehnt || item.Status == LeadershipItemStatus.Abgelehnt;
                if (involvesReject && st != item.Status && !await IsManagerAsync(pid, http, ua, repo)) return Results.Forbid();
                item.Status = st;
            }
            await repo.UpdateItemAsync(item);
            return Results.Ok();
        });

        g.MapDelete("/items/{id:int}", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo) =>
        {
            var item = await repo.GetItemAsync(id);
            if (item?.ProtocolId is not int pid || await EditableProtocolAsync(pid, http, ua, repo) is not LeadershipProtocol p) return Results.NotFound();
            if (p.Status != LeadershipProtocolStatus.Vorbereitung) return Results.BadRequest();
            if (!await IsManagerAsync(p.Id, http, ua, repo)) return Results.Forbid();
            await repo.DeleteItemAsync(id);
            return Results.Ok();
        });

        g.MapPost("/protocols/{id:int}/reorder", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, ReorderRequest r) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            if (p == null) return Results.NotFound();
            if (!await IsManagerAsync(p.Id, http, ua, repo)) return Results.Forbid();
            var items = (await repo.GetItemsAsync(p.Id)).ToDictionary(i => i.Id);
            var order = 20;
            foreach (var itemId in r.Ids ?? new())
            {
                if (!items.TryGetValue(itemId, out var it) || it.SortOrder == 10 || it.SortOrder == 10000) continue;
                it.SortOrder = Math.Min(order, 9990);
                order += 10;
                await repo.UpdateItemAsync(it);
            }
            return Results.Ok();
        });

        g.MapPost("/protocols/{id:int}/start", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            if (p == null) return Results.NotFound();
            await svc.StartAsync(p);
            return Results.Ok();
        });

        g.MapPost("/protocols/{id:int}/attendance", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo,
            LeadershipService svc, AttendanceRequest r) =>
        {
            var p = await EditableProtocolAsync(id, http, ua, repo);
            if (p == null) return Results.NotFound();
            var state = Enum.IsDefined(typeof(LeadershipService.AttendanceState), r.State) ? (LeadershipService.AttendanceState)r.State : LeadershipService.AttendanceState.Absent;
            return await svc.SetAttendanceAsync(p, r.MemberId, state) ? Results.Ok() : Results.BadRequest();
        });

        g.MapPost("/protocols/{id:int}/close", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc) =>
        {
            var p = await repo.GetProtocolAsync(id);
            if (p == null || !ua.Get(http)!.CanSeeCircle(p.Circle)) return Results.NotFound();
            if (p.Status == LeadershipProtocolStatus.Abgeschlossen) return Results.BadRequest();
            // Beenden durch die Protokollfuehrung (ohne gesetzte Protokollfuehrung: jeder im Kreis).
            if (p.KeeperMemberId != null && !await IsManagerAsync(p.Id, http, ua, repo)) return Results.Forbid();
            var (mailed, recipients) = await svc.CloseAsync(p, DisplayName(http));
            return Results.Json(new { ok = true, mailed, recipients });
        });

        g.MapGet("/protocols/{id:int}/pdf", async (int id, HttpContext http, UserAccessService ua, LeadershipRepository repo, LeadershipService svc) =>
        {
            var p = await repo.GetProtocolAsync(id);
            if (p == null || !ua.Get(http)!.CanSeeCircle(p.Circle)) return Results.NotFound();
            return Results.File(await svc.BuildPdfAsync(p), "application/pdf");
        });
    }

    // ------------------------------------------------------------------ Helfer

    /// <summary>Protokoll, das der Nutzer sehen UND bearbeiten darf (abgeschlossen: nur Admin).</summary>
    private static async Task<LeadershipProtocol?> EditableProtocolAsync(int id, HttpContext http, UserAccessService ua, LeadershipRepository repo)
    {
        var viewer = ua.Get(http);
        var p = await repo.GetProtocolAsync(id);
        if (p == null || viewer == null || !viewer.CanSeeCircle(p.Circle)) return null;
        if (p.Status == LeadershipProtocolStatus.Abgeschlossen && !viewer.IsAdmin) return null;
        return p;
    }

    /// <summary>Protokollfuehrung dieser Sitzung oder Admin. Ohne gesetzte Protokollfuehrung: jeder im Kreis.</summary>
    private static async Task<bool> IsManagerAsync(int protocolId, HttpContext http, UserAccessService ua, LeadershipRepository repo)
    {
        var viewer = ua.Get(http); var p = await repo.GetProtocolAsync(protocolId);
        if (viewer == null || p == null) return false;
        return viewer.IsAdmin || p.KeeperMemberId == null || viewer.MemberId == p.KeeperMemberId;
    }

    private static void ApplyProjectStatus(LeadershipProject x, string? status)
    {
        if (!Enum.TryParse<LeadershipProjectStatus>(status, true, out var st) || !Enum.IsDefined(st) || st == x.Status) return;
        x.Status = st;
        x.CompletedAt = st == LeadershipProjectStatus.Abgeschlossen ? DateTime.Now : null;
    }

    private static async Task<int> ResolveCircleAsync(LeadershipRepository repo, int? requested, int? sourceItemId)
    {
        if (sourceItemId is int sid && await repo.GetItemAsync(sid) is LeadershipItem item) return item.Circle;
        return requested is int c && LeadershipCircles.IsValid(c) ? c : LeadershipCircles.Large;
    }

    private static string DisplayName(HttpContext http)
    {
        var first = http.User.FindFirst("FirstName")?.Value;
        var last = http.User.FindFirst("LastName")?.Value;
        var full = $"{first} {last}".Trim();
        return full.Length > 0 ? full : http.User.Identity?.Name ?? "";
    }

    private static async Task<Dictionary<int, string>> MemberNamesAsync(MemberRepository members) =>
        (await members.GetAllAsync()).ToDictionary(m => m.Id, m => $"{m.FirstName} {m.LastName}");

    private static async Task<Dictionary<int, DateTime>> ProtocolDatesAsync(LeadershipRepository repo, CalendarRepository calendar)
    {
        var result = new Dictionary<int, DateTime>();
        foreach (var p in await repo.GetProtocolsAsync())
            if (await calendar.GetEventAsync(p.CalendarEventId) is CalendarEvent e) result[p.Id] = e.StartTime;
        return result;
    }
}

public record TaskRequest(string? Title, string? Description, int? Circle, int? AssigneeMemberId, DateTime? DueDate, int? SourceItemId = null, int? ProjectId = null);
public record ProjectRequest(string? Title, string? Description, int? Circle, int? OwnerMemberId, DateTime? DueDate, string? Status);
public record ItemRequest(string? Title, int? OwnerMemberId, string? Notes = null, string? Decision = null, string? Status = null, int? Section = null,
    int? TopicId = null, int? AreaId = null);
public record TopicRequest(string? Title, int? Circle, int? Kind, bool? IsArchived = null);
public record TopicEntryRequest(string? Title, string? Notes, int? TopicId = null);
public record ReorderRequest(List<int>? Ids);
public record AttendanceRequest(int MemberId, int State);
public record KeeperRequest(int? MemberId);
public record NoteRequest(string? Note);
