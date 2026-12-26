// Offline-Karte der Fuehrungshilfen auf <canvas>: liest die Kartendatei aus dem Inhaltspaket
// (Format siehe tools/karte/karte_bauen.py) und zeichnet darueber, was die Seite vorgibt.
// Gerechnet wird in C#, hier wird nur gezeichnet und getippt/geschoben/gezoomt.
// Koordinaten: Meter vom Nullpunkt der Karte, x nach Osten, y nach Sueden. Norden ist immer oben.
// Maus- UND Touch-Events und kein ES6, damit es auch auf aelteren iPads laeuft (siehe signature.js).
window.commandMap = (function () {
    "use strict";

    var LAYERS = ["forest", "housing", "industry", "green", "sport", "school", "lake", "parking", "stream",
        "rail", "building", "track", "sideRoad", "road", "mainRoad", "border", "houseNumber", "farmName"];
    var UNITS_PER_METER = 5;
    var MIN_SCALE = 0.012, MAX_SCALE = 8, START_SCALE = 0.22; // Pixel je Meter
    var LIMIT = 20000;   // Meter: weiter kann man die Karte nicht wegschieben
    var OVERSIZE = 1.4;  // Grundkarte groesser als der Ausschnitt, damit beim Schieben am Rand nichts fehlt
    var FONT = "system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif";
    var NAVY = "#003B70", PLUME = "#8A4F00", DANGER = "#B00020", STAGING = "#0057B8", CARE = "#1E7B34";

    var maps = {};    // offene Karten je Canvas-Id
    var files = {};   // gelesene Kartendateien je Adresse, bis die Seite neu geladen wird

    // ---- Kartendatei ----

    function parse(buffer) {
        var bytes = new Uint8Array(buffer), at = 7;
        if (String.fromCharCode.apply(null, bytes.subarray(0, 6)) !== "KARTE1") throw new Error("Unbekannte Karte");
        function number() { // Zickzack-Varint
            var result = 0, shift = 0, b;
            do { b = bytes[at++]; result |= (b & 127) << shift; shift += 7; } while (b > 127);
            return (result >>> 1) ^ -(result & 1);
        }
        var decoder = new TextDecoder(), names = [], n = number(), i;
        for (i = 0; i < n; i++) { var length = number(); names.push(decoder.decode(bytes.subarray(at, at + length))); at += length; }
        if (number() !== LAYERS.length) throw new Error("Unbekannte Karte");
        var layers = {};
        LAYERS.forEach(function (layer) {
            var named = layer === "sideRoad" || layer === "road" || layer === "mainRoad";
            var list = [], count = number();
            for (var f = 0; f < count; f++) {
                var feature = { name: names[number()], path: new Path2D(), left: 1e9, top: 1e9, right: -1e9, bottom: -1e9, points: [] };
                for (var parts = number(); parts > 0; parts--) {
                    var x = 0, y = 0;
                    for (var p = 0, points = number(); p < points; p++) {
                        x += number(); y += number();
                        var px = x / UNITS_PER_METER, py = y / UNITS_PER_METER;
                        if (p === 0) feature.path.moveTo(px, py); else feature.path.lineTo(px, py);
                        if (named && feature.name) feature.points.push(px, py); // nur fuer die Strassennamen
                        if (px < feature.left) feature.left = px;
                        if (px > feature.right) feature.right = px;
                        if (py < feature.top) feature.top = py;
                        if (py > feature.bottom) feature.bottom = py;
                    }
                }
                list.push(feature);
            }
            layers[layer] = list;
        });
        return layers;
    }

    function load(url) {
        if (!files[url]) {
            files[url] = fetch(url, { credentials: "same-origin" }).then(function (r) {
                if (!r.ok) throw new Error("HTTP " + r.status);
                return r.arrayBuffer();
            }).then(parse);
            files[url].catch(function () { delete files[url]; });
        }
        return files[url];
    }

    // ---- Grundkarte ----

    function drawBase(map) {
        var view = { x: map.view.x, y: map.view.y, scale: map.view.scale }, scale = view.scale;
        var width = Math.round(map.width * OVERSIZE), height = Math.round(map.height * OVERSIZE);
        var canvas = map.base ? map.base.canvas : document.createElement("canvas");
        canvas.width = Math.round(width * map.dpr); canvas.height = Math.round(height * map.dpr);
        var c = canvas.getContext("2d");
        var left = view.x - width / 2 / scale, right = view.x + width / 2 / scale;
        var top = view.y - height / 2 / scale, bottom = view.y + height / 2 / scale;
        function shown(layer) {
            return map.layers[layer].filter(function (f) { return f.right >= left && f.left <= right && f.bottom >= top && f.top <= bottom; });
        }

        c.fillStyle = "#F6F4EE";
        c.fillRect(0, 0, canvas.width, canvas.height);
        c.setTransform(map.dpr * scale, 0, 0, map.dpr * scale, map.dpr * (width / 2 - view.x * scale), map.dpr * (height / 2 - view.y * scale));
        c.lineCap = c.lineJoin = "round";
        function areas(layer, color) {
            c.fillStyle = color;
            shown(layer).forEach(function (f) { c.fill(f.path, "evenodd"); });
        }
        // Breite in Metern, aber mindestens "least" Pixel.
        function lines(layer, color, meters, least) {
            c.strokeStyle = color;
            c.lineWidth = Math.max(meters, least / scale);
            shown(layer).forEach(function (f) { c.stroke(f.path); });
        }
        areas("housing", "#EAE6E1");
        areas("industry", "#E6E0EA");
        areas("forest", "#C5DDB5");
        areas("green", "#DCEBCB");
        areas("school", "#F3E9CF");
        areas("sport", "#BFE0C4");
        areas("lake", "#A9CFE8");
        lines("stream", "#A9CFE8", 2, 1);
        if (scale > 0.15) areas("parking", "#D5DAE3");
        if (scale > 0.08) lines("track", "#FFFFFF", 2.5, 1);
        var roads = [["sideRoad", "#FFFFFF", 6, 1.2], ["road", "#FFF3B0", 8, 2.2], ["mainRoad", "#FFD98A", 9, 2.6]];
        roads.forEach(function (r) { lines(r[0], "#B9B2A8", r[2] + 1.5 / scale, r[3] + 1.4); });
        roads.forEach(function (r) { lines(r[0], r[1], r[2], r[3]); });
        if (scale > 0.1) {
            c.fillStyle = "#C9BFB6"; c.strokeStyle = "#9D9187"; c.lineWidth = 0.6 / scale;
            shown("building").forEach(function (f) { c.fill(f.path, "evenodd"); if (scale > 0.5) c.stroke(f.path); });
        }
        lines("rail", "#6B6B6B", 1.5, 1.6);
        c.setLineDash([8 / scale, 5 / scale]);
        [false, true].forEach(function (own) { // die eigene Gemeinde kraeftiger und obenauf
            c.strokeStyle = own ? "#8A4F9E" : "#B49AC0"; c.lineWidth = (own ? 2 : 1.2) / scale;
            shown("border").forEach(function (f) { if ((f.name === map.town) === own) c.stroke(f.path); });
        });
        c.setLineDash([]);

        c.setTransform(map.dpr, 0, 0, map.dpr, 0, 0);
        if (map.overlay && map.overlay.rain) drawRain(map, c, view, width, height);

        // Schrift in Bildschirmgroesse; was sich ueberdecken wuerde, faellt weg.
        c.textAlign = "center"; c.textBaseline = "middle";
        var taken = [];
        function free(l, t, r, b) {
            for (var i = 0; i < taken.length; i++) if (taken[i][0] < r && taken[i][2] > l && taken[i][1] < b && taken[i][3] > t) return false;
            taken.push([l, t, r, b]);
            return true;
        }
        function screenX(x) { return (x - view.x) * scale + width / 2; }
        function screenY(y) { return (y - view.y) * scale + height / 2; }
        // Heller Rand um die Schrift, damit sie auf jedem Grund lesbar ist.
        function halo(color, draw) {
            c.lineWidth = 3; c.strokeStyle = "rgba(255,255,255,.9)"; draw("strokeText");
            c.fillStyle = color; draw("fillText");
        }
        function label(f, size, color) {
            var x = screenX(f.left), y = screenY(f.top);
            c.font = size + "px " + FONT;
            var half = c.measureText(f.name).width / 2 + 2;
            if (free(x - half, y - size * 0.7, x + half, y + size * 0.7)) halo(color, function (how) { c[how](f.name, x, y); });
        }
        if (scale > 0.12) {
            var near = [];
            c.font = "bold 11px " + FONT;
            shown("mainRoad").concat(shown("road"), shown("sideRoad")).filter(function (f) { return f.name; })
                .sort(function (a, b) { return (b.right - b.left + b.bottom - b.top) - (a.right - a.left + a.bottom - a.top); })
                .forEach(function (f) { streetName(c, f, screenX, screenY, near, free, halo); });
        }
        if (scale > 0.06) shown("farmName").forEach(function (f) { label(f, 11, "#6B4A2B"); });
        if (scale > 1.1) shown("houseNumber").forEach(function (f) { label(f, 10, "#4A4A4A"); });
        map.base = { canvas: canvas, view: view, width: width, height: height };
    }

    // Name entlang der Strasse, Buchstabe fuer Buchstabe um die Mitte der Linie.
    function streetName(c, street, screenX, screenY, near, free, halo) {
        var points = [], total = 0, i;
        for (i = 0; i < street.points.length; i += 2) {
            var p = { x: screenX(street.points[i]), y: screenY(street.points[i + 1]), at: 0 };
            if (i) { var q = points[points.length - 1]; total += Math.sqrt((p.x - q.x) * (p.x - q.x) + (p.y - q.y) * (p.y - q.y)); }
            p.at = total;
            points.push(p);
        }
        var length = c.measureText(street.name).width;
        if (total < length * 1.1) return;
        function along(d) {
            var k = 1;
            while (k < points.length - 1 && points[k].at < d) k++;
            var a = points[k - 1], b = points[k], part = b.at > a.at ? (d - a.at) / (b.at - a.at) : 0;
            return { x: a.x + (b.x - a.x) * part, y: a.y + (b.y - a.y) * part, angle: Math.atan2(b.y - a.y, b.x - a.x) };
        }
        var middle = along(total / 2);
        // Derselbe Name nicht alle paar Zentimeter.
        if (near.some(function (n) { return n.name === street.name && Math.abs(n.x - middle.x) + Math.abs(n.y - middle.y) < 160; })) return;
        var turned = along(total / 2 - length / 2).x > along(total / 2 + length / 2).x; // sonst stuende der Name auf dem Kopf
        var letters = [], l = 1e9, t = 1e9, r = -1e9, b = -1e9, offset = -length / 2;
        for (i = 0; i < street.name.length; i++) {
            var w = c.measureText(street.name[i]).width, at = along(total / 2 + (offset + w / 2) * (turned ? -1 : 1));
            offset += w;
            letters.push({ text: street.name[i], x: at.x, y: at.y, angle: at.angle + (turned ? Math.PI : 0) });
            l = Math.min(l, at.x); r = Math.max(r, at.x); t = Math.min(t, at.y); b = Math.max(b, at.y);
        }
        if (!free(l - 6, t - 6, r + 6, b + 6)) return;
        near.push({ name: street.name, x: middle.x, y: middle.y });
        halo("#33302C", function (how) {
            letters.forEach(function (x) { c.save(); c.translate(x.x, x.y); c.rotate(x.angle); c[how](x.text, 0, 0); c.restore(); });
        });
    }

    // ---- Starkregen ----

    var DETAIL_FROM = 0.2, RAIN_ALPHA = 0.7, RAIN_KEEP = 40; // Pixel je Meter; Deckkraft; Kacheln im Speicher
    var tiles = {}, tileOrder = [];

    // Bild einer Kachel; geladene bleiben, bis zu viele neuere dazukommen.
    function rainTile(url) {
        var tile = tiles[url];
        if (tile && !(tile.failed && Date.now() - tile.failed > 5000)) {
            tileOrder.splice(tileOrder.indexOf(url), 1); tileOrder.push(url);
            return tile;
        }
        if (tile) tileOrder.splice(tileOrder.indexOf(url), 1);
        tile = tiles[url] = { image: new Image(), ready: false, failed: 0 };
        tileOrder.push(url);
        if (tileOrder.length > RAIN_KEEP) delete tiles[tileOrder.shift()];
        tile.done = new Promise(function (resolve) {
            tile.image.onload = function () { tile.ready = true; resolve(true); };
            tile.image.onerror = function () { tile.failed = Date.now(); resolve(false); };
        });
        tile.image.src = url;
        return tile;
    }

    function drawRain(map, c, view, width, height) {
        var set = view.scale >= DETAIL_FROM ? map.overlay.rain.detail : map.overlay.rain.overview, size = set.edge * view.scale;
        var missing = 0, failed = 0;
        // Auf ganze Pixel runden, sonst sieht man die Fugen zwischen den Kacheln.
        function X(i) { return Math.round((i * set.edge - view.x) * view.scale + width / 2); }
        function Y(j) { return Math.round((j * set.edge - view.y) * view.scale + height / 2); }
        c.globalAlpha = RAIN_ALPHA;
        set.tiles.forEach(function (t) {
            var x = X(t[0]), y = Y(t[1]);
            if (x > width || y > height || x + size < 0 || y + size < 0) return;
            var tile = rainTile(set.url + t[0] + "_" + t[1] + ".webp");
            if (tile.ready) { c.drawImage(tile.image, x, y, X(t[0] + 1) - x, Y(t[1] + 1) - y); return; }
            if (tile.failed) failed++; else { missing++; tile.done.then(function () { if (maps[map.canvas.id] === map) draw(map, true); }); }
        });
        c.globalAlpha = 1;
        // Fehlende Kacheln saehen sonst aus wie trockenes Gelaende.
        map.rainNote = failed ? "Wassertiefen nicht vollständig geladen" : missing ? "Wassertiefen werden geladen …" : "";
        clearTimeout(map.rainTimer);
        if (failed) map.rainTimer = setTimeout(function () { draw(map, true); }, 6000);
    }

    function rainKey(overlay) { return overlay && overlay.rain ? overlay.rain.detail.url : ""; }

    // Liest die Tiefenstufe an einer Stelle: Index der Farbe, -1 = keine, -2 = keine Kachel, -3 = nicht geladen.
    function rainDepth(set, x, y, colors) {
        var i = Math.floor(x / set.edge), j = Math.floor(y / set.edge);
        if (!set.tiles.some(function (t) { return t[0] === i && t[1] === j; })) return -2;
        var tile = rainTile(set.url + i + "_" + j + ".webp");
        return tile.done.then(function (ok) {
            if (!ok) return -3;
            var canvas = document.createElement("canvas"), c = canvas.getContext("2d"), size = tile.image.naturalWidth;
            canvas.width = canvas.height = 1;
            c.drawImage(tile.image, -Math.floor((x / set.edge - i) * size), -Math.floor((y / set.edge - j) * size));
            return depthIndex(c.getImageData(0, 0, 1, 1).data, 0, colors);
        });
    }

    // Index der Farbe, die dem Bildpunkt ab "at" am naechsten kommt; -1 = durchsichtig.
    function depthIndex(data, at, colors) {
        if (data[at + 3] < 128) return -1;
        var best = -1, least = 1e9;
        colors.forEach(function (color, index) {
            var rgb = parseInt(color.slice(1), 16), r = data[at] - (rgb >> 16), g = data[at + 1] - (rgb >> 8 & 255), b = data[at + 2] - (rgb & 255), off = r * r + g * g + b * b;
            if (off < least) { least = off; best = index; }
        });
        return best;
    }

    // Tiefste Stufe in einem Streifen um das Gebaeude an der Stelle, ohne Grundriss im Umkreis.
    // Ein Bildpunkt der Hilfsbilder ist ein Meter: eines zeigt, wo gesucht wird, das andere die Kacheln.
    function rainAround(id, set, x, y, colors, beside, around) {
        var test = document.createElement("canvas").getContext("2d");
        var building = maps[id].layers.building.filter(function (f) {
            return f.left <= x && f.right >= x && f.top <= y && f.bottom >= y && test.isPointInPath(f.path, x, y, "evenodd");
        })[0];
        var left = Math.floor(building ? building.left - beside : x - around), top = Math.floor(building ? building.top - beside : y - around);
        var width = Math.ceil(building ? building.right + beside : x + around) - left, height = Math.ceil(building ? building.bottom + beside : y + around) - top;
        function blank() { var c = document.createElement("canvas"); c.width = width; c.height = height; c = c.getContext("2d"); c.translate(-left, -top); return c; }
        var search = blank(), water = blank();
        if (building) { search.lineWidth = 2 * beside; search.lineJoin = "round"; search.stroke(building.path); }
        else { search.arc(x, y, around, 0, 2 * Math.PI); search.fill(); }
        water.imageSmoothingEnabled = false;
        var needed = set.tiles.filter(function (t) {
            return t[0] * set.edge < left + width && (t[0] + 1) * set.edge > left && t[1] * set.edge < top + height && (t[1] + 1) * set.edge > top;
        });
        var result = { depth: -2, building: !!building };
        if (!needed.length) return result;
        return Promise.all(needed.map(function (t) {
            var tile = rainTile(set.url + t[0] + "_" + t[1] + ".webp");
            return tile.done.then(function (ok) { if (ok) water.drawImage(tile.image, t[0] * set.edge, t[1] * set.edge, set.edge, set.edge); return ok; });
        })).then(function (loaded) {
            if (loaded.indexOf(false) >= 0) { result.depth = -3; return result; }
            var where = search.getImageData(0, 0, width, height).data, depths = water.getImageData(0, 0, width, height).data;
            result.depth = -1;
            for (var i = 0; i < where.length; i += 4) if (where[i + 3]) result.depth = Math.max(result.depth, depthIndex(depths, i, colors));
            return result;
        });
    }

    // ---- Lagedarstellung ----

    var SIGNS_URL = "taktische-zeichen.json?v=1";
    // Ein Zeichen ist auf der Karte immer gleich gross, kleiner als ein Haus: 8 m breit. Weit herausgezoomt bleibt es
    // gerade noch zu finden. Den Treffer beim Antippen rechnet SketchGeometry.cs.
    var SIGN_METERS = 8, SIGN_RATIO = 38 / 56, SIGN_LEAST = 14, SIGN_LABELS_FROM = 1.1;
    var signs = null, signsLoading = false;

    function loadSigns() {
        if (signs || signsLoading) return;
        signsLoading = true;
        fetch(SIGNS_URL, { credentials: "same-origin" }).then(function (r) {
            if (!r.ok) throw new Error("HTTP " + r.status);
            return r.json();
        }).then(function (groups) {
            signs = {};
            groups.forEach(function (g) { g.signs.forEach(function (s) { signs[s.name] = { svg: s.svg, image: null }; }); });
            redraw();
        }).catch(function () { signsLoading = false; });
    }

    function redraw() { Object.keys(maps).forEach(function (id) { draw(maps[id], false); }); }

    // Bild eines Zeichens; null, solange es noch entsteht.
    function signImage(name) {
        var sign = signs && signs[name];
        if (!sign) return null;
        if (!sign.image) {
            sign.image = new Image();
            sign.image.onload = redraw;
            sign.image.src = "data:image/svg+xml," + encodeURIComponent(sign.svg);
        }
        return sign.image.complete && sign.image.naturalWidth ? sign.image : null;
    }

    function drawSketch(map, c, sketch) {
        var view = map.view;
        function X(p) { return (p.x - view.x) * view.scale + map.width / 2; }
        function Y(p) { return (p.y - view.y) * view.scale + map.height / 2; }
        function text(value, x, y, color, size) {
            c.font = "bold " + (size || 13) + "px " + FONT; c.lineWidth = 4; c.lineJoin = "round";
            c.strokeStyle = "rgba(255,255,255,.95)"; c.strokeText(value, x, y);
            c.fillStyle = color; c.fillText(value, x, y);
        }
        // Schild eines Einsatzabschnitts mittig ueber ihm, damit sich Nachbarn nicht verdecken: Bezeichnung, darunter die Leitung.
        function plate(s) {
            var lines = [s.label, s.leader].filter(Boolean);
            if (!lines.length) return;
            var xs = s.points.map(X), middle = (Math.min.apply(null, xs) + Math.max.apply(null, xs)) / 2;
            function font(i) { c.font = (i || !s.label ? "" : "bold ") + "13px " + FONT; }
            var width = 14 + Math.max.apply(null, lines.map(function (t, i) { font(i); return c.measureText(t).width; }));
            var height = 6 + 17 * lines.length, y = Math.min.apply(null, s.points.map(Y)) - 14 - height;
            c.fillStyle = "#fff"; c.fillRect(middle - width / 2 - 2, y - 2, width + 4, height + 4);
            c.fillStyle = s.color; c.fillRect(middle - width / 2, y, width, height);
            c.fillStyle = "#fff";
            lines.forEach(function (t, i) { font(i); c.fillText(t, middle, y + 12 + 17 * i); });
        }
        c.textAlign = "center"; c.textBaseline = "middle"; c.lineCap = c.lineJoin = "round";
        // Einsatzabschnitte liegen unter allem anderen.
        function each(draw) {
            [true, false].forEach(function (sections) {
                sketch.shapes.forEach(function (s, index) { if ((s.kind === "section") === sections) draw(s, index); });
            });
        }
        each(function (s, index) {
            var section = s.kind === "section", circle = s.kind === "circle", first = s.points[0];
            c.beginPath();
            if (circle) c.arc(X(first), Y(first), s.radius * view.scale, 0, 2 * Math.PI);
            else s.points.forEach(function (p, i) { if (i) c.lineTo(X(p), Y(p)); else c.moveTo(X(p), Y(p)); });
            if (section || s.kind === "area") c.closePath();
            c.strokeStyle = c.fillStyle = s.color;
            if (s.kind !== "line") { c.globalAlpha = section ? 0.1 : 0.18; c.fill(); c.globalAlpha = 1; }
            // Grenze eines Abschnitts: breite Strichpunktlinie auf weissem Grund.
            if (section) { c.strokeStyle = "rgba(255,255,255,.9)"; c.lineWidth = 9; c.stroke(); c.strokeStyle = s.color; }
            c.lineWidth = (index === sketch.selectedShape ? 5 : 3) + (section ? 2 : 0);
            c.setLineDash(section ? [18, 10, 1, 10] : s.dashed ? [10, 8] : []);
            c.stroke();
            c.setLineDash([]);
            if (index === sketch.selectedShape) s.points.forEach(function (p) {
                c.beginPath(); c.arc(X(p), Y(p), 8, 0, 2 * Math.PI);
                c.fillStyle = "#fff"; c.fill(); c.strokeStyle = NAVY; c.lineWidth = 3; c.stroke();
            });
        });
        // Beschriftung ueber allen Zeichnungen: Linie in der Mitte, Flaeche im Schwerpunkt der Ecken.
        sketch.shapes.forEach(function (s) {
            if (s.kind === "section") { plate(s); return; }
            if (!s.label) return;
            var n = s.points.length, at = { x: 0, y: 0 };
            if (s.kind === "line") {
                var a = s.points[Math.floor((n - 1) / 2)], b = s.points[Math.ceil((n - 1) / 2)];
                at = { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 };
            } else s.points.forEach(function (p) { at.x += p.x / n; at.y += p.y / n; });
            text(s.label, X(at), Y(at) - (s.kind === "area" ? 0 : 14), s.color);
        });
        sketch.symbols.forEach(function (s, index) {
            var image = signImage(s.name), width = Math.max(SIGN_LEAST, SIGN_METERS * view.scale), height = width * SIGN_RATIO;
            var x = X(s) - width / 2, y = Y(s) - height / 2;
            c.fillStyle = "#fff"; c.fillRect(x, y, width, height);
            if (image) c.drawImage(image, x, y, width, height);
            var chosen = index === sketch.selectedSymbol;
            c.strokeStyle = chosen ? DANGER : "#555"; c.lineWidth = chosen ? 3 : 1; c.strokeRect(x, y, width, height);
            // Beschriftung erst, wenn einzelne Haeuser zu erkennen sind: sonst verdeckt sie die Karte.
            if (!chosen && view.scale < SIGN_LABELS_FROM) return;
            var size = clamp(height / 2, 10, 13);
            if (s.top) text(s.top, X(s), y - size * 0.7, "#111", size);
            if (s.bottom) text(s.bottom, X(s), y + height + size * 0.8, "#111", size);
        });
    }

    // Was der Finger zum Verschieben fasst: das gewaehlte Zeichen oder ein Punkt der gewaehlten Zeichnung.
    function handleAt(map, x, y) {
        var sketch = map.overlay && map.overlay.sketch;
        if (!sketch) return null;
        function near(p, dx, dy) {
            return Math.abs((p.x - map.view.x) * map.view.scale + map.width / 2 - x) <= dx && Math.abs((p.y - map.view.y) * map.view.scale + map.height / 2 - y) <= dy;
        }
        var symbol = sketch.symbols[sketch.selectedSymbol], shape = sketch.shapes[sketch.selectedShape];
        if (symbol && near(symbol, Math.max(22, SIGN_METERS / 2 * map.view.scale + 8), 22)) return { index: 0, point: symbol, x: symbol.x, y: symbol.y };
        if (shape) for (var i = shape.points.length - 1; i >= 0; i--)
            if (near(shape.points[i], 22, 22)) return { index: i, point: shape.points[i], x: shape.points[i].x, y: shape.points[i].y };
        return null;
    }

    // ---- Orte, Umkreis, Keule ----

    function drawOverlay(map, c) {
        var o = map.overlay, view = map.view;
        if (!o) return;
        function X(p) { return (p.x - view.x) * view.scale + map.width / 2; }
        function Y(p) { return (p.y - view.y) * view.scale + map.height / 2; }
        function circle(x, y, r, fill, stroke, width) {
            c.beginPath(); c.arc(x, y, r, 0, 2 * Math.PI);
            if (fill) { c.fillStyle = fill; c.fill(); }
            if (stroke) { c.strokeStyle = stroke; c.lineWidth = width; c.stroke(); }
        }
        function letter(text, x, y, size) { c.fillStyle = "#fff"; c.font = "bold " + size + "px " + FONT; c.fillText(text, x, y + size * 0.05); }
        function marker(p, half) {
            circle(X(p), Y(p), half + 1.5, "#fff");
            circle(X(p), Y(p), half, p.color);
            letter(p.letter, X(p), Y(p), half * 1.3);
        }
        // Schlauchleitung: Pumpen durchgezaehlt; die an der Einsatzstelle rueckt neben deren Marke.
        function relay(r) {
            var end = r.course[r.course.length - 1];
            function disc(x, y, text, color, half) { circle(x, y, half + 2, "#fff"); circle(x, y, half, color); letter(text, x, y, Math.min(13, half * 1.2)); }
            c.lineJoin = "round";
            c.beginPath();
            r.course.forEach(function (p, i) { if (i) c.lineTo(X(p), Y(p)); else c.moveTo(X(p), Y(p)); });
            [["#fff", 8], [STAGING, 4.5]].forEach(function (s) { c.strokeStyle = s[0]; c.lineWidth = s[1]; c.stroke(); });
            r.between.forEach(function (p) { circle(X(p), Y(p), 8, "#fff"); circle(X(p), Y(p), 6, STAGING); });
            if (r.source && !r.pumps.length) disc(X(r.source), Y(r.source), "W", STAGING, 12);
            if (r.target) disc(X(r.target), Y(r.target), "E", DANGER, 12);
            r.pumps.forEach(function (p, i) {
                var last = Math.abs(p.x - end.x) + Math.abs(p.y - end.y) < 1;
                disc(X(p) + (last ? 20 : 0), Y(p), String(i + 1), NAVY, last ? 9.5 : 12);
            });
        }
        // Pendelverkehr: Hinweg blau, Rueckweg gruen, beide rechts der Strassenmitte wie gefahren wird; Begegnung orange darunter.
        function shuttle(s) {
            function stroke(points, color, width) {
                if (!points.length) return;
                c.beginPath();
                points.forEach(function (p, i) { if (i) c.lineTo(p[0], p[1]); else c.moveTo(p[0], p[1]); });
                c.strokeStyle = color; c.lineWidth = width; c.stroke();
            }
            function pixels(points) { return points.map(function (p) { return [X(p), Y(p)]; }); }
            // Ruft at(x, y, dx, dy) alle "every" Pixel entlang der Linie auf; dx, dy ist die Fahrtrichtung.
            function along(line, first, every, at) {
                var next = first, done = 0;
                for (var i = 1; i < line.length; i++) {
                    var dx = line[i][0] - line[i - 1][0], dy = line[i][1] - line[i - 1][1], length = Math.sqrt(dx * dx + dy * dy);
                    for (; length && next <= done + length; next += every) at(line[i - 1][0] + dx * (next - done) / length, line[i - 1][1] + dy * (next - done) / length, dx / length, dy / length);
                    done += length;
                }
            }
            function beside(line) {
                var total = 0, shifted = [];
                for (var i = 1; i < line.length; i++) total += Math.abs(line[i][0] - line[i - 1][0]) + Math.abs(line[i][1] - line[i - 1][1]);
                along(line, 0, Math.max(3.75, total / 4000), function (x, y, dx, dy) { shifted.push([x - dy * 2.5, y + dx * 2.5]); });
                return shifted;
            }
            c.lineJoin = "round";
            s.meeting.forEach(function (points) { stroke(pixels(points), "#FF9800", 14); });
            var ways = [[beside(pixels(s.out)), STAGING], [beside(pixels(s.back)), CARE]];
            ways.forEach(function (w) { stroke(w[0], "#fff", 5.5); });
            ways.forEach(function (w) { stroke(w[0], w[1], 3.5); });
            ways.forEach(function (w) {
                along(w[0], 45, 110, function (x, y, dx, dy) {
                    if (x < -20 || y < -20 || x > map.width + 20 || y > map.height + 20) return;
                    c.beginPath();
                    c.moveTo(x + dx * 7, y + dy * 7);
                    c.lineTo(x - dx * 4.2 - dy * 5.6, y - dy * 4.2 + dx * 5.6);
                    c.lineTo(x - dx * 4.2 + dy * 5.6, y - dy * 4.2 - dx * 5.6);
                    c.closePath();
                    c.strokeStyle = "#fff"; c.lineWidth = 2.5; c.stroke();
                    c.fillStyle = w[1]; c.fill();
                });
            });
            [[s.source, "W", STAGING], [s.target, "Ü", DANGER]].forEach(function (m) {
                if (!m[0]) return;
                circle(X(m[0]), Y(m[0]), 15, "#fff"); circle(X(m[0]), Y(m[0]), 13, m[2]); letter(m[1], X(m[0]), Y(m[0]), 15);
            });
        }
        function squares(list, color, prefix) {
            list.slice().reverse().forEach(function (p) {
                c.fillStyle = "#fff"; c.fillRect(X(p) - 13, Y(p) - 13, 26, 26);
                c.fillStyle = color; c.fillRect(X(p) - 12, Y(p) - 12, 24, 24);
                letter(prefix + p.number, X(p), Y(p), 12);
            });
        }
        function sites() {
            o.sites.forEach(function (p) { marker(p, 10); });
            if (o.site) marker(o.site, 15);
        }
        c.textAlign = "center"; c.textBaseline = "middle"; c.lineCap = "round";
        if (o.sketch) { sites(); drawSketch(map, c, o.sketch); return; }
        if (o.plume) {
            c.beginPath();
            o.plume.forEach(function (p, i) { if (i) c.lineTo(X(p), Y(p)); else c.moveTo(X(p), Y(p)); });
            c.closePath();
            c.fillStyle = "rgba(138,79,0,.18)"; c.fill();
            c.strokeStyle = PLUME; c.lineWidth = 2; c.stroke();
        }
        if (o.selected) c.globalAlpha = 0.35;
        o.places.forEach(function (p) { marker(p, 10); });
        c.globalAlpha = 1;
        if (o.selected) {
            circle(X(o.selected), Y(o.selected), o.radius * view.scale, "rgba(0,59,112,.08)", NAVY, 2);
            marker(o.selected, 15);
            squares(o.staging, STAGING, "B");
            squares(o.care, CARE, "T");
        }
        sites();
        o.hit.forEach(function (p) { circle(X(p), Y(p), 16, null, PLUME, 3); });
        if (o.relay) relay(o.relay);
        if (o.shuttle) shuttle(o.shuttle);
        if (o.source) {
            var x = X(o.source), y = Y(o.source), arm = 11;
            circle(x, y, o.danger * view.scale, "rgba(176,0,32,.15)", DANGER, 2);
            c.lineWidth = 4;
            c.beginPath(); c.moveTo(x - arm, y - arm); c.lineTo(x + arm, y + arm); c.moveTo(x - arm, y + arm); c.lineTo(x + arm, y - arm); c.stroke();
        }
    }

    // Bild fuer den Bildschirm: Grundkarte mitbewegen, darueber alles frisch. Die Grundkarte wird
    // erst neu gezeichnet, wenn die Karte kurz ruht - sonst ruckelt das Schieben.
    function draw(map, baseChanged) {
        if (baseChanged) {
            clearTimeout(map.timer);
            map.timer = setTimeout(function () { if (map.layers) { drawBase(map); frame(map); } }, map.base ? 80 : 0);
        }
        if (map.waiting) return;
        map.waiting = true;
        requestAnimationFrame(function () { map.waiting = false; frame(map); });
    }

    function frame(map) {
        var c = map.canvas.getContext("2d"), base = map.base, view = map.view;
        c.setTransform(map.dpr, 0, 0, map.dpr, 0, 0);
        c.fillStyle = "#F6F4EE";
        c.fillRect(0, 0, map.width, map.height);
        if (!base) return;
        var factor = view.scale / base.view.scale, w = base.width * factor, h = base.height * factor;
        c.drawImage(base.canvas, (base.view.x - view.x) * view.scale + map.width / 2 - w / 2, (base.view.y - view.y) * view.scale + map.height / 2 - h / 2, w, h);
        drawOverlay(map, c);
        if (map.overlay && map.overlay.rain && map.rainNote) {
            c.font = "bold 13px " + FONT; c.textAlign = "left"; c.textBaseline = "middle";
            c.fillStyle = NAVY; c.fillRect(8, 8, c.measureText(map.rainNote).width + 16, 28);
            c.fillStyle = "#fff"; c.fillText(map.rainNote, 16, 23);
        }
    }

    function measure(map) {
        map.width = map.canvas.clientWidth; map.height = map.canvas.clientHeight;
        map.dpr = Math.min(window.devicePixelRatio || 1, 2);
        map.canvas.width = Math.round(map.width * map.dpr); map.canvas.height = Math.round(map.height * map.dpr);
    }

    // ---- Bedienung ----

    function clamp(value, low, high) { return Math.max(low, Math.min(high, value)); }

    // Der Punkt unter dem Finger (x, y) bleibt beim Schieben und Zoomen unter dem Finger.
    function move(map, x, y, panX, panY, zoom) {
        var old = map.view, scale = clamp(old.scale * zoom, MIN_SCALE, MAX_SCALE);
        var dx = x - map.width / 2, dy = y - map.height / 2;
        map.view = {
            x: clamp(old.x + dx / old.scale - (dx + panX) / scale, -LIMIT, LIMIT),
            y: clamp(old.y + dy / old.scale - (dy + panY) / scale, -LIMIT, LIMIT),
            scale: scale
        };
        draw(map, true);
    }

    function listen(map) {
        var canvas = map.canvas, last = null, travelled = 0, several = false, held = null;
        canvas.style.touchAction = "none"; // Verhindert Browser-Gesten (Scroll/Zoom) auf der Karte (iOS 13+).

        function fingers(e) {
            var r = canvas.getBoundingClientRect(), t = e.touches || [e];
            var a = { x: t[0].clientX - r.left, y: t[0].clientY - r.top };
            if (t.length < 2) return { x: a.x, y: a.y, count: 1, spread: 0 };
            var b = { x: t[1].clientX - r.left, y: t[1].clientY - r.top };
            return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2, count: 2, spread: Math.max(1, Math.sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y))) };
        }
        function start(e) {
            if (!e.touches && e.button) return;
            e.preventDefault();
            if (!last) { travelled = 0; several = false; }
            last = fingers(e);
            if (last.count > 1) several = true;
            if (!several) held = handleAt(map, last.x, last.y);
            else if (held) { held.point.x = held.x; held.point.y = held.y; held = null; draw(map, false); } // zweiter Finger: doch zoomen
            map.holding = !!held;
        }
        function go(e) {
            if (!last) return;
            e.preventDefault();
            var now = fingers(e);
            if (now.count !== last.count) { last = now; return; }
            travelled += Math.abs(now.x - last.x) + Math.abs(now.y - last.y);
            if (held) {
                if (travelled > 8) { held.point.x += (now.x - last.x) / map.view.scale; held.point.y += (now.y - last.y) / map.view.scale; draw(map, false); }
            }
            else if (travelled > 8 || several) move(map, last.x, last.y, now.x - last.x, now.y - last.y, now.count > 1 ? now.spread / last.spread : 1);
            last = now;
        }
        function end(e) {
            if (!last) return;
            if (e.touches && e.touches.length) { last = fingers(e); return; }
            var tap = e.type !== "touchcancel" && !several && travelled <= 8 ? last : null;
            var moved = held && travelled > 8 ? held : null;
            last = held = null;
            map.holding = false;
            if (moved) map.page.invokeMethodAsync("Moved", moved.index, moved.point.x, moved.point.y);
            if (tap && map.layers) map.page.invokeMethodAsync("Tapped",
                (tap.x - map.width / 2) / map.view.scale + map.view.x, (tap.y - map.height / 2) / map.view.scale + map.view.y, 1 / map.view.scale);
        }
        function wheel(e) {
            e.preventDefault();
            var r = canvas.getBoundingClientRect();
            move(map, e.clientX - r.left, e.clientY - r.top, 0, 0, Math.exp(-e.deltaY * (e.deltaMode ? 0.05 : 0.0015)));
        }
        function resize() {
            // Beim Drucken bleibt das Bild, wie es ist; nur die Groesse auf dem Papier aendert sich.
            if (window.matchMedia("print").matches || !canvas.clientWidth || (canvas.clientWidth === map.width && canvas.clientHeight === map.height)) return;
            measure(map);
            draw(map, true);
        }
        var active = { passive: false };
        var all = [[canvas, "touchstart", start], [canvas, "touchmove", go], [canvas, "touchend", end], [canvas, "touchcancel", end],
            [canvas, "mousedown", start], [window, "mousemove", go], [window, "mouseup", end], [canvas, "wheel", wheel], [window, "resize", resize]];
        all.forEach(function (l) { l[0].addEventListener(l[1], l[2], active); });
        map.stop = function () { all.forEach(function (l) { l[0].removeEventListener(l[1], l[2], active); }); };
    }

    return {
        // Liefert true, sobald die Karte steht; false, wenn die Datei fehlt oder nicht lesbar ist.
        attach: function (id, url, town, page) {
            var canvas = document.getElementById(id);
            if (!canvas) return false;
            var map = maps[id] = { canvas: canvas, page: page, town: town, view: { x: 0, y: 0, scale: START_SCALE }, overlay: null, base: null, layers: null };
            measure(map);
            listen(map);
            return load(url).then(function (layers) {
                if (maps[id] !== map) return true; // inzwischen verlassen
                map.layers = layers;
                draw(map, true);
                return true;
            }, function () { return false; });
        },
        overlay: function (id, overlay) { var map = maps[id]; if (map && !map.holding) {
            var rainChanged = rainKey(map.overlay) !== rainKey(overlay);
            map.overlay = overlay;
            if (overlay.sketch) loadSigns();
            draw(map, rainChanged);
        } },
        rainDepth: rainDepth,
        rainAround: rainAround,
        // Zeigt den ganzen Umkreis um einen Punkt.
        focus: function (id, x, y, radius) {
            var map = maps[id];
            if (!map) return;
            map.view = { x: x, y: y, scale: clamp(Math.min(map.width, map.height) / (2.15 * radius), MIN_SCALE, MAX_SCALE) };
            draw(map, true);
        },
        scrollTo: function (id) { var map = maps[id]; if (map) map.canvas.scrollIntoView({ block: "nearest", behavior: "smooth" }); },
        zoom: function (id, factor) { var map = maps[id]; if (map) move(map, map.width / 2, map.height / 2, 0, 0, factor); },
        detach: function (id) { var map = maps[id]; if (map) { clearTimeout(map.timer); clearTimeout(map.rainTimer); map.stop(); delete maps[id]; } }
    };
})();
