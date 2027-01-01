using LinqToDB;
using LinqToDB.Data;
using FeuerwehrListen.Models;

namespace FeuerwehrListen.Data;

public class AppDbConnection : DataConnection
{
    public AppDbConnection(DataOptions<AppDbConnection> options) : base(options.Options)
    {
    }

    public ITable<AttendanceList> AttendanceLists => this.GetTable<AttendanceList>();
    public ITable<OperationList> OperationLists => this.GetTable<OperationList>();
    public ITable<AttendanceEntry> AttendanceEntries => this.GetTable<AttendanceEntry>();
    public ITable<OperationEntry> OperationEntries => this.GetTable<OperationEntry>();
    public ITable<User> Users => this.GetTable<User>();
    public ITable<MemberAbsence> MemberAbsences => this.GetTable<MemberAbsence>();
    public ITable<DeviceSession> DeviceSessions => this.GetTable<DeviceSession>();
    public ITable<LeadershipProtocol> LeadershipProtocols => this.GetTable<LeadershipProtocol>();
    public ITable<LeadershipItem> LeadershipItems => this.GetTable<LeadershipItem>();
    public ITable<LeadershipTask> LeadershipTasks => this.GetTable<LeadershipTask>();
    public ITable<LeadershipTopic> LeadershipTopics => this.GetTable<LeadershipTopic>();
    public ITable<LeadershipProject> LeadershipProjects => this.GetTable<LeadershipProject>();
    public ITable<ApiKey> ApiKeys => this.GetTable<ApiKey>();
    public ITable<PermissionKey> PermissionKeys => this.GetTable<PermissionKey>();
    public ITable<UserPermissionKey> UserPermissionKeys => this.GetTable<UserPermissionKey>();
    public ITable<SsoClient> SsoClients => this.GetTable<SsoClient>();
    public ITable<ScheduledList> ScheduledLists => this.GetTable<ScheduledList>();
    public ITable<Vehicle> Vehicles => this.GetTable<Vehicle>();
    public ITable<Member> Members => this.GetTable<Member>();
    public ITable<MemberUnit> MemberUnits => this.GetTable<MemberUnit>();
    public ITable<OperationFunctionDef> OperationFunctionDefs => this.GetTable<OperationFunctionDef>();
    public ITable<OperationEntryFunction> OperationEntryFunctions => this.GetTable<OperationEntryFunction>();
    public ITable<Keyword> Keywords => this.GetTable<Keyword>();
    public ITable<PersonalRequirement> PersonalRequirements => this.GetTable<PersonalRequirement>();
    
    public ITable<FireSafetyWatch> FireSafetyWatches => this.GetTable<FireSafetyWatch>();
    public ITable<FireSafetyWatchRequirement> FireSafetyWatchRequirements => this.GetTable<FireSafetyWatchRequirement>();
    public ITable<FireSafetyWatchEntry> FireSafetyWatchEntries => this.GetTable<FireSafetyWatchEntry>();
    public ITable<AppSetting> AppSettings => this.GetTable<AppSetting>();
    public ITable<Defect> Defects => this.GetTable<Defect>();
    public ITable<DefectStatusChange> DefectStatusChanges => this.GetTable<DefectStatusChange>();
    public ITable<OperationReport> OperationReports => this.GetTable<OperationReport>();
    public ITable<OperationReportExternalForce> OperationReportExternalForces => this.GetTable<OperationReportExternalForce>();
    public ITable<OperationReportMittel> OperationReportMittels => this.GetTable<OperationReportMittel>();
    public ITable<OperationReportVehicleStrength> OperationReportVehicleStrengths => this.GetTable<OperationReportVehicleStrength>();

    public ITable<Room> Rooms => this.GetTable<Room>();
    public ITable<CalendarEvent> CalendarEvents => this.GetTable<CalendarEvent>();
    public ITable<CalendarEventSeries> CalendarEventSeriesSet => this.GetTable<CalendarEventSeries>();
    public ITable<CalendarEventResource> CalendarEventResources => this.GetTable<CalendarEventResource>();
}

