// RackPulse · Host del mapa de locales (ORC-186, ADR-002 §10).
//
// C# -> JS (CoreWebView2.PostWebMessageAsJson):
//   { type: "init", sites: [...], settings: {...}, theme: "Dark"|"Light", palette: {...} }
//   { type: "focusSite", siteId }
//   { type: "setTheme", theme, palette }
//   { type: "zoom", delta }            controles flotantes (+ / −)
//   { type: "fitSites" }               control «centrar»
//   { type: "beginPinAdjust", siteId }  UX · ORC-235: pin arrastrable / clic para recolocar
//   { type: "endPinAdjust", revert }    revert = true devuelve el pin a su posición original
// JS -> C# (window.chrome.webview.postMessage):
//   { type: "mapReady", mode: "maplibre"|"fallback", provider }
//   { type: "siteHover", siteId, x, y, width, height, selected }
//   { type: "siteLeave", siteId, reason: "pointer"|"move"|"deselect" }
//   { type: "siteClick", siteId, x, y, width, height }
//   { type: "pinMoved", siteId, lat, lon, final }   UX · ORC-235 (final = soltar o clic)
//   { type: "pinAdjustCancelled", siteId }           Escape durante el ajuste
//
// Política de teselas OSM: sin precarga (prefetchZoomDelta = 0), caché del navegador y sin descargas masivas.
// Mapbox no está soportado: cualquier URL que lo contenga se descarta.
// UX · ORC-235: solo teselas raster (OSM o plantilla validada); la atribución se escapa siempre (texto plano).
(function () {
    "use strict";

    var OSM_TILES = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    var OSM_ATTRIBUTION = "© OpenStreetMap contributors";
    var LOAD_TIMEOUT_MS = 10000;
    var PIN_THROTTLE_MS = 60;

    var bridge = (window.chrome && window.chrome.webview) ? window.chrome.webview : null;

    var state = {
        sites: [],
        settings: null,
        theme: "Light",
        palette: null,
        selectedId: null,
        hoveredId: null,
        mode: "pending",         // pending | maplibre | fallback
        styleKey: null,          // proveedor + estilo aplicado
        map: null,
        loadTimer: 0,
        markers: {},             // siteId -> { el, marker? }
        initialized: false,
        adjust: null             // UX · ORC-235: { siteId, original: {lat, lon}, current: {lat, lon}, lastSent }
    };

    // ------------------------------------------------------------------ utilidades

    function post(message) {
        if (!bridge) {
            return;
        }
        try {
            bridge.postMessage(message);
        } catch (e) {
            // El host se está cerrando: nada que hacer.
        }
    }

    function isMapbox(url) {
        return typeof url === "string" && url.toLowerCase().indexOf("mapbox") >= 0;
    }

    function countOf(text, token) {
        var count = 0, index = text.indexOf(token);
        while (index >= 0) {
            count++;
            index = text.indexOf(token, index + token.length);
        }
        return count;
    }

    // Mismas reglas que RackPulse.Core.Maps.MapTileTemplateValidator (última barrera antes de MapLibre).
    function isSafeTileTemplate(url) {
        if (typeof url !== "string") {
            return false;
        }
        var t = url.trim();
        if (t.length < 12 || t.length > 512) {
            return false;
        }
        if (/[\s<>"'`\\]/.test(t) || /[\u0000-\u001f\u007f]/.test(t)) {
            return false;
        }
        if (!/^https?:\/\//i.test(t) || isMapbox(t)) {
            return false;
        }
        if (countOf(t, "{z}") !== 1 || countOf(t, "{x}") !== 1 || countOf(t, "{y}") !== 1) {
            return false;
        }
        var stripped = t.replace("{z}", "0").replace("{x}", "0").replace("{y}", "0");
        if (stripped.indexOf("{") >= 0 || stripped.indexOf("}") >= 0) {
            return false;
        }
        try {
            var u = new URL(stripped);
            return (u.protocol === "https:" || u.protocol === "http:") && !!u.hostname && !u.username && !u.password;
        } catch (e) {
            return false;
        }
    }

    function safeTileUrl(settings) {
        var url = settings && settings.tileUrlTemplate;
        return isSafeTileTemplate(url) ? url.trim() : OSM_TILES;
    }

    function isOsmTiles(settings) {
        return safeTileUrl(settings) === OSM_TILES;
    }

    // Escapa a entidades HTML: AttributionControl y la atribución de la fuente se insertan como HTML.
    function escapeHtml(text) {
        return String(text)
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;")
            .replace(/'/g, "&#39;");
    }

    // Texto plano (sin escapar) de la atribución visible.
    function attributionText(settings) {
        var raw = settings && settings.attribution ? String(settings.attribution).trim() : "";
        // Plantilla insegura descartada → se usa OSM y su atribución.
        if (!raw || !isSafeTileTemplate(settings && settings.tileUrlTemplate)) {
            return OSM_ATTRIBUTION;
        }
        // Con las teselas de OpenStreetMap, su atribución es obligatoria aunque la configuración la omita.
        if (isOsmTiles(settings) && raw.indexOf("OpenStreetMap") < 0) {
            return OSM_ATTRIBUTION + " · " + raw;
        }
        return raw;
    }

    function attributionHtml(settings) {
        return escapeHtml(attributionText(settings));
    }

    function boundsOf(el) {
        var r = el.getBoundingClientRect();
        return { x: r.left, y: r.top, width: r.width, height: r.height };
    }

    function applyPalette(palette) {
        if (!palette) {
            return;
        }
        var root = document.documentElement.style;
        var map = {
            canvas: "--rp-canvas", surface: "--rp-surface", elevated: "--rp-elevated", border: "--rp-border",
            textPrimary: "--rp-text", textSecondary: "--rp-text2", accent: "--rp-accent", onAccent: "--rp-on-accent",
            linkUp: "--rp-ok", poe: "--rp-warn", portFree: "--rp-free", font: "--rp-font", mono: "--rp-mono"
        };
        Object.keys(map).forEach(function (key) {
            if (palette[key]) {
                root.setProperty(map[key], palette[key]);
            }
        });
        document.documentElement.style.colorScheme = state.theme === "Light" ? "light" : "dark";
    }

    function cssVar(name) {
        return getComputedStyle(document.documentElement).getPropertyValue(name).trim();
    }

    // ------------------------------------------------------------------ marcadores (compartidos)

    var PIN_SVG =
        '<svg viewBox="0 0 30 38" aria-hidden="true">' +
        // Chincheta de línea fina (design/RackPulse-iconos.figcraft): sin círculo central ni anillo en la punta;
        // dentro de la cabeza, el glifo de rack. La punta inferior es la coordenada del local.
        '<path class="pin" d="M15 36.4C11.4 30.4 3 21.4 3 13.6A12 12 0 1 1 27 13.6C27 21.4 18.6 30.4 15 36.4Z"/>' +
        '<path class="glyph" d="M10.5 7.6H19.5V19.6H10.5ZM10.5 11.6H19.5M10.5 15.6H19.5"/>' +
        "</svg>";

    function isOperational(site) {
        var s = (site.status || "").toLowerCase();
        return s.indexOf("operativ") >= 0 || s.indexOf("activ") >= 0 || s === "ok";
    }

    function createMarkerElement(site) {
        var el = document.createElement("div");
        el.className = "rp-marker" + (isOperational(site) ? "" : " is-warn");
        el.setAttribute("role", "button");
        el.setAttribute("aria-label", site.name);
        el.innerHTML = PIN_SVG;

        el.addEventListener("mouseenter", function () {
            state.hoveredId = site.id;
            var b = boundsOf(el);
            post({ type: "siteHover", siteId: site.id, x: b.x, y: b.y, width: b.width, height: b.height, selected: state.selectedId === site.id });
        });
        el.addEventListener("mouseleave", function () {
            if (state.hoveredId === site.id) {
                state.hoveredId = null;
            }
            post({ type: "siteLeave", siteId: site.id, reason: "pointer" });
        });
        el.addEventListener("click", function (ev) {
            ev.stopPropagation();
            if (state.adjust) {
                return; // en modo ajuste el clic sobre un pin no cambia la selección
            }
            selectSite(site.id);
            var b = boundsOf(el);
            post({ type: "siteClick", siteId: site.id, x: b.x, y: b.y, width: b.width, height: b.height });
        });
        // En modo ajuste el pin del local debe dejar pasar el puntero: MapLibre inicia el arrastre del marcador desde el
        // mapa y el mapa offline arrastra el pin desde su contenedor.
        var isAdjustingThis = function () { return !!state.adjust && state.adjust.siteId === site.id; };
        el.addEventListener("pointerdown", function (ev) { if (!isAdjustingThis()) { ev.stopPropagation(); } });
        el.addEventListener("mousedown", function (ev) { if (!isAdjustingThis()) { ev.stopPropagation(); } });
        return el;
    }

    function selectSite(siteId) {
        state.selectedId = siteId;
        Object.keys(state.markers).forEach(function (id) {
            state.markers[id].el.classList.toggle("is-selected", id === siteId);
        });
    }

    function findSite(siteId) {
        for (var i = 0; i < state.sites.length; i++) {
            if (state.sites[i].id === siteId) {
                return state.sites[i];
            }
        }
        return null;
    }

    function clearMarkers() {
        Object.keys(state.markers).forEach(function (id) {
            var m = state.markers[id];
            if (m.marker) {
                m.marker.remove();
            } else if (m.el.parentNode) {
                m.el.parentNode.removeChild(m.el);
            }
        });
        state.markers = {};
    }

    function announceSelected() {
        if (!state.selectedId || !state.markers[state.selectedId]) {
            return;
        }
        var el = state.markers[state.selectedId].el;
        var b = boundsOf(el);
        post({ type: "siteHover", siteId: state.selectedId, x: b.x, y: b.y, width: b.width, height: b.height, selected: true });
    }

    // ------------------------------------------------------------------ MapLibre GL

    function buildStyle(settings) {
        // UX · ORC-235: el mapa de locales es siempre raster (OSM o plantilla personalizada validada).
        return {
            version: 8,
            sources: {
                osm: {
                    type: "raster",
                    tiles: [safeTileUrl(settings)],
                    tileSize: 256,
                    maxzoom: 19,
                    attribution: attributionHtml(settings)
                }
            },
            layers: [
                { id: "rp-background", type: "background", paint: { "background-color": cssVar("--rp-canvas") || "black" } },
                { id: "osm", type: "raster", source: "osm", paint: rasterPaint() }
            ]
        };
    }

    function rasterPaint() {
        // Atenúa las teselas OSM en modo oscuro para respetar el tema UniFi Dark.
        return state.theme === "Light"
            ? { "raster-saturation": -0.15, "raster-brightness-max": 1, "raster-contrast": 0 }
            : { "raster-saturation": -0.75, "raster-brightness-max": 0.55, "raster-contrast": 0.1 };
    }

    function styleKeyOf(settings) {
        if (!settings) {
            return "osm";
        }
        return "raster|" + safeTileUrl(settings) + "|" + attributionText(settings);
    }

    function startMapLibre() {
        if (!window.maplibregl || window.__rpMapLibreFailed) {
            startFallback();
            return;
        }

        var settings = state.settings || {};
        var center = settings.defaultCenter || { lat: 40.4168, lon: -3.7038 };
        var map;
        try {
            map = new window.maplibregl.Map({
                container: "map",
                style: buildStyle(settings),
                center: [center.lon, center.lat],
                zoom: typeof settings.defaultZoom === "number" ? settings.defaultZoom : 6,
                attributionControl: false,
                prefetchZoomDelta: 0,        // política OSM: sin precarga
                refreshExpiredTiles: false,
                maxTileCacheSize: 256,
                fadeDuration: 150,
                dragRotate: false,
                pitchWithRotate: false
            });
        } catch (e) {
            startFallback();
            return;
        }

        state.map = map;
        state.mode = "maplibre";
        state.styleKey = styleKeyOf(settings);
        map.touchZoomRotate.disableRotation();
        state.attribution = new window.maplibregl.AttributionControl({ compact: false, customAttribution: attributionHtml(settings) });
        map.addControl(state.attribution, "bottom-right");
        map.addControl(new window.maplibregl.ScaleControl({ maxWidth: 100, unit: "metric" }), "bottom-left");

        state.loadTimer = window.setTimeout(function () {
            // Sin red o estilo inaccesible: se pasa al mapa offline sin romper la página.
            if (state.mode === "maplibre" && !map.loaded()) {
                destroyMapLibre();
                startFallback();
            }
        }, LOAD_TIMEOUT_MS);

        map.on("load", function () {
            window.clearTimeout(state.loadTimer);
            renderMarkers();
            if (state.selectedId && findSite(state.selectedId)) {
                focusSite(state.selectedId);   // «focusSite» recibido antes de cargar el mapa
            } else {
                fitSites(false);
            }
            post({ type: "mapReady", mode: "maplibre", provider: settings.provider || "OsmRaster" });
        });

        map.on("error", function () {
            // Teselas no disponibles: el temporizador de carga pasa al mapa offline si el estilo no llega a cargar.
        });

        map.on("movestart", function (ev) {
            if (ev && ev.originalEvent && state.selectedId) {
                post({ type: "siteLeave", siteId: state.selectedId, reason: "move" });
            }
        });
        map.on("moveend", announceSelected);
        // Tras un cambio de estilo (proveedor), se vuelve a aplicar la atenuación del tema.
        map.on("styledata", applyThemeToMap);
        map.on("click", function (ev) {
            if (state.adjust) {
                // Modo ajuste: el clic recoloca el pin sin deseleccionar el local.
                if (ev && ev.lngLat) {
                    var ll = ev.lngLat.wrap();
                    movePinTo(ll.lat, ll.lng, true);
                }
                return;
            }
            if (state.selectedId) {
                var id = state.selectedId;
                selectSite(null);
                post({ type: "siteLeave", siteId: id, reason: "deselect" });
            }
        });
    }

    function destroyMapLibre() {
        window.clearTimeout(state.loadTimer);
        clearMarkers();
        if (state.map) {
            try { state.map.remove(); } catch (e) { /* ignorado */ }
        }
        state.map = null;
    }

    function renderMarkers() {
        clearMarkers();
        if (state.mode === "fallback") {
            renderFallbackMarkers();
            return;
        }
        if (!state.map) {
            return;
        }
        state.sites.forEach(function (site) {
            var el = createMarkerElement(site);
            var marker = new window.maplibregl.Marker({ element: el, anchor: "bottom" })
                .setLngLat([site.lon, site.lat])
                .addTo(state.map);
            state.markers[site.id] = { el: el, marker: marker };
        });
        selectSite(state.selectedId);
        reapplyAdjust();
    }

    function applySettings(settings) {
        state.settings = settings || state.settings;
        if (state.mode !== "maplibre" || !state.map) {
            return;
        }
        var key = styleKeyOf(state.settings);
        if (key !== state.styleKey) {
            state.styleKey = key;
            try {
                state.map.setStyle(buildStyle(state.settings));
            } catch (e) { /* se conserva el estilo anterior */ }
            try {
                if (state.attribution) {
                    state.map.removeControl(state.attribution);
                }
                state.attribution = new window.maplibregl.AttributionControl({ compact: false, customAttribution: attributionHtml(state.settings) });
                state.map.addControl(state.attribution, "bottom-right");
            } catch (e) { /* atribución anterior conservada */ }
        }
    }

    function applyThemeToMap() {
        if (state.mode === "maplibre" && state.map && state.map.isStyleLoaded() && state.map.getLayer("osm")) {
            var paint = rasterPaint();
            Object.keys(paint).forEach(function (k) { state.map.setPaintProperty("osm", k, paint[k]); });
            if (state.map.getLayer("rp-background")) {
                state.map.setPaintProperty("rp-background", "background-color", cssVar("--rp-canvas") || "black");
            }
        } else if (state.mode === "fallback") {
            drawFallback();
        }
    }

    // ------------------------------------------------------------------ vista común

    function fitSites(animate) {
        if (state.sites.length === 0) {
            return;
        }
        if (state.mode === "maplibre" && state.map) {
            if (state.sites.length === 1) {
                state.map.easeTo({ center: [state.sites[0].lon, state.sites[0].lat], zoom: 14, duration: animate ? 600 : 0 });
                return;
            }
            var b = new window.maplibregl.LngLatBounds();
            state.sites.forEach(function (s) { b.extend([s.lon, s.lat]); });
            state.map.fitBounds(b, { padding: 80, maxZoom: 15, duration: animate ? 600 : 0 });
        } else if (state.mode === "fallback") {
            fallbackFit();
            drawFallback();
        }
    }

    function focusSite(siteId) {
        var site = findSite(siteId);
        if (!site) {
            return;
        }
        selectSite(siteId);
        if (state.mode === "maplibre" && state.map) {
            var zoom = Math.max(state.map.getZoom(), 14);
            state.map.flyTo({ center: [site.lon, site.lat], zoom: zoom, speed: 1.4, essential: true });
        } else if (state.mode === "fallback") {
            fb.center = { lon: site.lon, lat: site.lat };
            fb.zoom = Math.max(fb.zoom, 12);
            drawFallback();
            announceSelected();
        }
    }

    function zoomBy(delta) {
        if (state.mode === "maplibre" && state.map) {
            state.map.easeTo({ zoom: state.map.getZoom() + delta, duration: 250 });
        } else if (state.mode === "fallback") {
            fb.zoom = Math.max(1, Math.min(18, fb.zoom + delta));
            drawFallback();
        }
    }

    // ------------------------------------------------------------------ mapa offline (canvas)

    var fb = { center: { lon: -3.7038, lat: 40.4168 }, zoom: 6, dragging: null, bound: false };

    function project(lon, lat, zoom) {
        var scale = 256 * Math.pow(2, zoom);
        var x = (lon + 180) / 360 * scale;
        var s = Math.sin(lat * Math.PI / 180);
        s = Math.max(-0.9999, Math.min(0.9999, s));
        var y = (0.5 - Math.log((1 + s) / (1 - s)) / (4 * Math.PI)) * scale;
        return { x: x, y: y };
    }

    function unproject(x, y, zoom) {
        var scale = 256 * Math.pow(2, zoom);
        var lon = x / scale * 360 - 180;
        var n = Math.PI - 2 * Math.PI * y / scale;
        var lat = 180 / Math.PI * Math.atan(0.5 * (Math.exp(n) - Math.exp(-n)));
        return { lon: lon, lat: lat };
    }

    function toScreen(lon, lat) {
        var host = document.getElementById("fallback");
        var c = project(fb.center.lon, fb.center.lat, fb.zoom);
        var p = project(lon, lat, fb.zoom);
        return { x: p.x - c.x + host.clientWidth / 2, y: p.y - c.y + host.clientHeight / 2 };
    }

    function fallbackFit() {
        if (state.sites.length === 0) {
            var d = (state.settings && state.settings.defaultCenter) || fb.center;
            fb.center = { lon: d.lon, lat: d.lat };
            return;
        }
        var minLon = 180, maxLon = -180, minLat = 90, maxLat = -90;
        state.sites.forEach(function (s) {
            minLon = Math.min(minLon, s.lon); maxLon = Math.max(maxLon, s.lon);
            minLat = Math.min(minLat, s.lat); maxLat = Math.max(maxLat, s.lat);
        });
        fb.center = { lon: (minLon + maxLon) / 2, lat: (minLat + maxLat) / 2 };
        var host = document.getElementById("fallback");
        var w = Math.max(200, host.clientWidth - 160), h = Math.max(200, host.clientHeight - 160);
        var zoom = 15;
        while (zoom > 2) {
            var a = project(minLon, maxLat, zoom), b = project(maxLon, minLat, zoom);
            if (b.x - a.x <= w && b.y - a.y <= h) {
                break;
            }
            zoom -= 0.5;
        }
        fb.zoom = zoom;
    }

    function drawFallback() {
        var host = document.getElementById("fallback");
        var canvas = document.getElementById("fallback-canvas");
        var dpr = window.devicePixelRatio || 1;
        var w = host.clientWidth, h = host.clientHeight;
        if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
            canvas.width = Math.round(w * dpr);
            canvas.height = Math.round(h * dpr);
        }
        var ctx = canvas.getContext("2d");
        ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
        ctx.fillStyle = cssVar("--rp-canvas") || "black";
        ctx.fillRect(0, 0, w, h);

        // Retícula de meridianos y paralelos: paso adaptado al zoom.
        var step = fb.zoom >= 13 ? 0.005 : fb.zoom >= 11 ? 0.02 : fb.zoom >= 9 ? 0.1 : fb.zoom >= 7 ? 0.5 : fb.zoom >= 5 ? 2 : 10;
        var tl = unproject(project(fb.center.lon, fb.center.lat, fb.zoom).x - w / 2, project(fb.center.lon, fb.center.lat, fb.zoom).y - h / 2, fb.zoom);
        var br = unproject(project(fb.center.lon, fb.center.lat, fb.zoom).x + w / 2, project(fb.center.lon, fb.center.lat, fb.zoom).y + h / 2, fb.zoom);

        ctx.strokeStyle = cssVar("--rp-border") || "gray";
        ctx.lineWidth = 1;
        ctx.globalAlpha = 0.55;
        ctx.beginPath();
        for (var lon = Math.floor(tl.lon / step) * step; lon <= br.lon; lon += step) {
            var x = Math.round(toScreen(lon, fb.center.lat).x) + 0.5;
            ctx.moveTo(x, 0); ctx.lineTo(x, h);
        }
        for (var lat = Math.floor(br.lat / step) * step; lat <= tl.lat; lat += step) {
            var y = Math.round(toScreen(fb.center.lon, lat).y) + 0.5;
            ctx.moveTo(0, y); ctx.lineTo(w, y);
        }
        ctx.stroke();
        ctx.globalAlpha = 1;

        // Etiquetas de ciudad bajo cada local (esquema, sin datos de terceros).
        ctx.font = "11px " + (cssVar("--rp-font") || "sans-serif");
        ctx.fillStyle = cssVar("--rp-text2") || "gray";
        ctx.textAlign = "center";
        state.sites.forEach(function (s) {
            var p = toScreen(s.lon, s.lat);
            ctx.fillText((s.city || "").toUpperCase(), p.x, p.y + 18);
        });

        positionFallbackMarkers();
    }

    function renderFallbackMarkers() {
        var layer = document.getElementById("fallback-markers");
        state.sites.forEach(function (site) {
            var el = createMarkerElement(site);
            layer.appendChild(el);
            state.markers[site.id] = { el: el, marker: null };
        });
        selectSite(state.selectedId);
        reapplyAdjust();
        positionFallbackMarkers();
    }

    function positionFallbackMarkers() {
        state.sites.forEach(function (site) {
            var m = state.markers[site.id];
            if (!m || m.marker) {
                return;
            }
            var p = toScreen(site.lon, site.lat);
            m.el.style.left = (p.x - 12.5) + "px"; // .rp-marker mide 25 × 31,667 px
            m.el.style.top = (p.y - 31.667) + "px";
        });
    }

    function bindFallbackInput() {
        if (fb.bound) {
            return;
        }
        fb.bound = true;
        var host = document.getElementById("fallback");
        host.addEventListener("pointerdown", function (ev) {
            if (state.adjust && ev.target && ev.target.closest && ev.target.closest(".rp-marker.is-adjusting")) {
                // UX · ORC-235: arrastre del pin en el mapa offline.
                fb.dragging = { x: ev.clientX, y: ev.clientY, moved: false, pin: true };
                host.setPointerCapture(ev.pointerId);
                return;
            }
            fb.dragging = { x: ev.clientX, y: ev.clientY, moved: false };
            host.setPointerCapture(ev.pointerId);
            host.classList.add("is-dragging");
        });
        host.addEventListener("pointermove", function (ev) {
            if (!fb.dragging) {
                return;
            }
            var dx = ev.clientX - fb.dragging.x, dy = ev.clientY - fb.dragging.y;
            if (fb.dragging.pin) {
                fb.dragging.moved = true;
                var dragged = fallbackLatLon(ev);
                movePinTo(dragged.lat, dragged.lon, false);
                return;
            }
            if (!fb.dragging.moved && Math.abs(dx) + Math.abs(dy) > 3 && state.selectedId) {
                post({ type: "siteLeave", siteId: state.selectedId, reason: "move" });
            }
            fb.dragging.moved = fb.dragging.moved || Math.abs(dx) + Math.abs(dy) > 3;
            var c = project(fb.center.lon, fb.center.lat, fb.zoom);
            fb.center = unproject(c.x - dx, c.y - dy, fb.zoom);
            fb.dragging.x = ev.clientX; fb.dragging.y = ev.clientY;
            drawFallback();
        });
        var end = function (ev) {
            if (!fb.dragging) {
                return;
            }
            var moved = fb.dragging.moved;
            var pinDrag = !!fb.dragging.pin;
            fb.dragging = null;
            host.classList.remove("is-dragging");
            try { host.releasePointerCapture(ev.pointerId); } catch (e) { /* ignorado */ }
            if (state.adjust && (pinDrag || !moved)) {
                // Soltar el pin o clic sobre el mapa offline: posición final.
                var p = fallbackLatLon(ev);
                movePinTo(p.lat, p.lon, true);
                return;
            }
            if (moved) {
                announceSelected();
            } else if (state.selectedId) {
                var id = state.selectedId;
                selectSite(null);
                post({ type: "siteLeave", siteId: id, reason: "deselect" });
            }
        };
        host.addEventListener("pointerup", end);
        host.addEventListener("pointercancel", end);
        host.addEventListener("wheel", function (ev) {
            ev.preventDefault();
            fb.zoom = Math.max(1, Math.min(18, fb.zoom + (ev.deltaY < 0 ? 0.5 : -0.5)));
            drawFallback();
        }, { passive: false });
        window.addEventListener("resize", function () {
            if (state.mode === "fallback") {
                drawFallback();
            }
        });
    }

    function startFallback() {
        state.mode = "fallback";
        document.getElementById("map").style.display = "none";
        document.getElementById("fallback").classList.add("is-active");
        document.getElementById("offline-badge").classList.add("is-visible");
        var attribution = document.getElementById("fallback-attribution");
        attribution.textContent = attributionText(state.settings);
        attribution.style.display = "block";
        bindFallbackInput();
        clearMarkers();
        renderFallbackMarkers();
        fallbackFit();
        if (state.selectedId && findSite(state.selectedId)) {
            focusSite(state.selectedId);
        } else {
            drawFallback();
        }
        post({ type: "mapReady", mode: "fallback", provider: (state.settings && state.settings.provider) || "OsmRaster" });
    }

    // ------------------------------------------------------------------ UX · ORC-235: ajuste del pin

    function clampLat(lat) {
        return Math.max(-85.05112878, Math.min(85.05112878, lat));
    }

    function wrapLon(lon) {
        var w = ((lon + 180) % 360 + 360) % 360 - 180;
        return w === -180 && lon > 0 ? 180 : w;
    }

    function fallbackLatLon(ev) {
        var host = document.getElementById("fallback");
        var rect = host.getBoundingClientRect();
        var c = project(fb.center.lon, fb.center.lat, fb.zoom);
        // La punta del pin está en su borde inferior: el puntero marca la punta.
        var x = c.x + (ev.clientX - rect.left) - host.clientWidth / 2;
        var y = c.y + (ev.clientY - rect.top) - host.clientHeight / 2;
        return unproject(x, y, fb.zoom);
    }

    function onMarkerDrag() {
        if (!state.adjust) {
            return;
        }
        var m = state.markers[state.adjust.siteId];
        if (!m || !m.marker) {
            return;
        }
        var ll = m.marker.getLngLat().wrap();
        movePinTo(ll.lat, ll.lng, false, true);
    }

    function onMarkerDragEnd() {
        if (!state.adjust) {
            return;
        }
        var m = state.markers[state.adjust.siteId];
        if (!m || !m.marker) {
            return;
        }
        var ll = m.marker.getLngLat().wrap();
        movePinTo(ll.lat, ll.lng, true, true);
    }

    // Mueve el pin en ajuste a (lat, lon) y lo notifica a C#; «final» se envía siempre, el arrastre se limita a ~60 ms.
    function movePinTo(lat, lon, final, fromMarker) {
        var a = state.adjust;
        if (!a || typeof lat !== "number" || typeof lon !== "number" || !isFinite(lat) || !isFinite(lon)) {
            return;
        }
        lat = clampLat(lat);
        lon = wrapLon(lon);
        a.current = { lat: lat, lon: lon };
        var site = findSite(a.siteId);
        if (site) {
            site.lat = lat;
            site.lon = lon;
        }
        var m = state.markers[a.siteId];
        if (m && m.marker && !fromMarker) {
            m.marker.setLngLat([lon, lat]);
        } else if (m && !m.marker) {
            positionFallbackMarkers();
        }
        var now = Date.now();
        if (!final && now - a.lastSent < PIN_THROTTLE_MS) {
            return;
        }
        a.lastSent = now;
        post({ type: "pinMoved", siteId: a.siteId, lat: lat, lon: lon, final: !!final });
    }

    // Aplica el estado visual y el arrastre del modo ajuste al marcador actual (tras volver a pintar marcadores).
    function reapplyAdjust() {
        var a = state.adjust;
        if (!a) {
            return;
        }
        var m = state.markers[a.siteId];
        if (!m) {
            return;
        }
        m.el.classList.add("is-adjusting");
        if (m.marker) {
            if (a.current) {
                m.marker.setLngLat([a.current.lon, a.current.lat]);
            }
            m.marker.setDraggable(true);
            m.marker.off("drag", onMarkerDrag);
            m.marker.off("dragend", onMarkerDragEnd);
            m.marker.on("drag", onMarkerDrag);
            m.marker.on("dragend", onMarkerDragEnd);
        }
    }

    function beginPinAdjust(siteId) {
        var site = findSite(siteId);
        if (!site) {
            return;
        }
        if (state.adjust && state.adjust.siteId !== siteId) {
            endPinAdjust(true);
        }
        if (!state.adjust) {
            state.adjust = { siteId: siteId, original: { lat: site.lat, lon: site.lon }, current: null, lastSent: 0 };
        }
        selectSite(siteId);
        document.body.classList.add("rp-pin-adjusting");
        reapplyAdjust();
    }

    function endPinAdjust(revert) {
        var a = state.adjust;
        if (!a) {
            return;
        }
        state.adjust = null;
        document.body.classList.remove("rp-pin-adjusting");
        var site = findSite(a.siteId);
        if (revert && site) {
            site.lat = a.original.lat;
            site.lon = a.original.lon;
        }
        var m = state.markers[a.siteId];
        if (m) {
            m.el.classList.remove("is-adjusting");
            if (m.marker) {
                m.marker.off("drag", onMarkerDrag);
                m.marker.off("dragend", onMarkerDragEnd);
                m.marker.setDraggable(false);
                if (site) {
                    m.marker.setLngLat([site.lon, site.lat]);
                }
            } else {
                positionFallbackMarkers();
            }
        }
        if (state.mode === "fallback") {
            drawFallback();
        }
    }

    document.addEventListener("keydown", function (ev) {
        if (state.adjust && (ev.key === "Escape" || ev.key === "Esc")) {
            ev.preventDefault();
            var id = state.adjust.siteId;
            endPinAdjust(true);
            post({ type: "pinAdjustCancelled", siteId: id });
        }
    });

    // ------------------------------------------------------------------ mensajes desde C#

    function onInit(msg) {
        state.sites = Array.isArray(msg.sites) ? msg.sites : [];
        if (state.adjust) {
            var adjusting = findSite(state.adjust.siteId);
            if (!adjusting) {
                state.adjust = null;
                document.body.classList.remove("rp-pin-adjusting");
            } else {
                state.adjust.original = { lat: adjusting.lat, lon: adjusting.lon };
                if (state.adjust.current) {
                    adjusting.lat = state.adjust.current.lat;
                    adjusting.lon = state.adjust.current.lon;
                }
            }
        }
        if (msg.theme) {
            state.theme = msg.theme;
        }
        applyPalette(msg.palette);

        if (!state.initialized) {
            state.initialized = true;
            state.settings = msg.settings || null;
            startMapLibre();
            return;
        }

        applySettings(msg.settings);
        applyThemeToMap();
        if (state.selectedId && !findSite(state.selectedId)) {
            state.selectedId = null;
        }
        if (state.mode === "fallback") {
            clearMarkers();
            renderFallbackMarkers();
            drawFallback();
        } else if (state.map && state.map.loaded()) {
            renderMarkers();
        }
    }

    function handle(msg) {
        if (!msg || typeof msg !== "object") {
            return;
        }
        try {
            switch (msg.type) {
                case "init":
                    onInit(msg);
                    break;
                case "focusSite":
                    focusSite(msg.siteId);
                    break;
                case "setTheme":
                    state.theme = msg.theme || state.theme;
                    applyPalette(msg.palette);
                    applyThemeToMap();
                    break;
                case "zoom":
                    zoomBy(typeof msg.delta === "number" ? msg.delta : 1);
                    break;
                case "fitSites":
                    fitSites(true);
                    break;
                case "beginPinAdjust":
                    beginPinAdjust(msg.siteId);
                    break;
                case "endPinAdjust":
                    endPinAdjust(msg.revert === true);
                    break;
                default:
                    break;
            }
        } catch (e) {
            // Nunca se propaga un error al host: el mapa sigue vivo.
            if (window.console) {
                console.warn("RackPulse map:", e);
            }
        }
    }

    if (bridge) {
        bridge.addEventListener("message", function (ev) {
            handle(ev.data);
        });
    } else {
        // Abierto fuera de WebView2 (depuración): datos vacíos, mapa offline si no hay MapLibre.
        window.addEventListener("load", function () {
            handle({ type: "init", sites: [], settings: null, theme: "Light" });
        });
    }
})();
