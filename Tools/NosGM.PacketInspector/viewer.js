"use strict";
const $ = id => document.getElementById(id);
const hosts = ["Login", "World"];
let language = "es";
let numeric;
const translateText = (es, en) => language === "en" ? en : es;
const translations = [];
for (const attr of ["textContent", "aria-label", "placeholder"]) {
    const key = attr === "textContent" ? "data-en" : "data-en-" + attr;
    for (const element of document.querySelectorAll("[" + key + "]")) {
        const es = attr === "textContent" ? element.textContent : element.getAttribute(attr);
        const en = element.getAttribute(key);
        translations.push(() => {
            if (attr === "textContent") element.textContent = translateText(es, en);
            else element.setAttribute(attr, translateText(es, en));
        });
    }
}

function setLanguage(value) {
    language = value === "en" ? "en" : "es";
    document.documentElement.lang = $("language").value = language;
    numeric = new Intl.NumberFormat(translateText("es-DO", "en-US"));
    for (const translate of translations) translate();
    render();
    renderStatus();
}
const time = ms => new Date(ms).toISOString().slice(11, 23);
const flow = {IN: ["Entrada", "Inbound"], OUT: ["Salida", "Outbound"], INFO: ["Aviso", "Notice"]};
let paused = false, finished = false, error = false, lastSync = Date.now(), rows = [], lost = 0;

// Classic scripts can load the two generated siblings even on file://.
// No HTTP server, payload interpolation, eval or HTML insertion.
function read(host) {
    return new Promise(resolve => {
        const tag = document.createElement("script");
        tag.src = host + ".js?t=" + Date.now();
        tag.onload = () => { tag.remove(); resolve(true); };
        tag.onerror = () => { tag.remove(); resolve(false); };
        document.head.append(tag);
    });
}

function renderStatus() {
    const label = paused ? translateText("En pausa", "Paused") : error ? translateText("Faltan archivos del informe", "Missing report files") : finished ? translateText("Prueba finalizada", "Test complete") :
        rows.length ? translateText("En vivo", "Live") : translateText("Esperando datos", "Waiting for data");
    if ($("status").textContent !== label) $("status").textContent = label;
    $("status").className = error ? "error" : paused || finished || !rows.length ? "" : "live";
    $("pause").disabled = finished;
    $("pause").textContent = paused ? translateText("Reanudar", "Resume") : translateText("Pausar", "Pause");
}

function graph() {
    const buckets = Array.from({length: 60}, () => [0, 0, 0]);
    const end = Math.floor((finished && rows.length ? rows[0].unixMs : lastSync) / 1000);
    for (const e of rows) {
        const slot = 59 - end + Math.floor(e.unixMs / 1000);
        if (slot < 0 || slot > 59) continue;
        if (e.alert) buckets[slot][2]++;
        else if (e.direction === "IN") buckets[slot][0]++;
        else if (e.direction === "OUT") buckets[slot][1]++;
    }
    const peak = Math.max(...buckets.map(([a, b, c]) => a + b + c));
    $("scale").textContent = translateText("Máximo de ", "Peak of ") + peak + translateText(" eventos/s", " events/s");
    $("end").textContent = time(end * 1000).slice(0, 8) + " UTC";
    $("bars").replaceChildren(...buckets.map((counts, i) => {
        const bar = document.createElement("div");
        bar.title = time((end - 59 + i) * 1000).slice(0, 8) + " UTC · " +
            counts[0] + translateText(" entradas · ", " inbound · ") + counts[1] + translateText(" salidas · ", " outbound · ") + counts[2] + translateText(" alertas", " alerts");
        counts.forEach((value, n) => {
            if (!value) return;
            const segment = document.createElement("i");
            segment.className = ["in", "out", "alert"][n];
            segment.style.height = (100 * value / peak) + "%";
            bar.append(segment);
        });
        return bar;
    }));
}

function table() {
    const host = $("host").value, direction = $("flow").value, conn = $("connection").value.trim();
    const query = $("kind").value.trim().toLowerCase();
    const visible = rows.filter(e => (!host || e.host === host) && (!direction || e.direction === direction) &&
        (!conn || String(e.connection) === conn) && (!$("warnings").checked || e.alert) &&
        e.kind.toLowerCase().includes(query));
    $("counter").textContent = visible.length + translateText(" de ", " of ") + rows.length +
        (lost ? " · " + numeric.format(lost) + translateText(" anteriores reemplazados", " older events replaced") : "");
    $("empty").hidden = visible.length > 0;
    $("empty").textContent = error ? translateText("Abre el informe junto a Login.js y World.js.", "Open the report in the same folder as Login.js and World.js.") :
        !rows.length && !finished ? translateText("Esperando que comience la prueba local…", "Waiting for the local test to start…") : translateText("Ningún evento coincide con estos filtros.", "No events match these filters.");
    $("events").replaceChildren(...visible.map(e => {
        const tr = document.createElement("tr");
        if (e.alert) tr.className = "alert";
        const cells = [time(e.unixMs), e.host, "#" + e.connection, e.alert ? translateText("Alerta", "Alert") : translateText(...flow[e.direction]),
            e.kind, e.bytes ? numeric.format(e.bytes) : "—"];
        cells.forEach((value, index) => {
            const td = tr.insertCell();
            td.textContent = value;
            if (index === 3 && !e.alert) td.className = e.direction.toLowerCase();
        });
        return tr;
    }));
}

let reports = [];
function render() {
    const total = key => reports.reduce((sum, r) => sum + (r.data?.snapshot[key] ?? 0), 0);
    for (const key of ["frames", "writes", "noReplies", "alerts"]) $(key).textContent = numeric.format(total(key));
    $("bytesIn").textContent = numeric.format(total("bytesIn")) + translateText(" B de entrada", " B received");
    $("bytesOut").textContent = numeric.format(total("bytesOut")) + translateText(" B de salida", " B sent");
    lost = total("overwritten");
    rows = reports.flatMap(({host, data}) => (data?.snapshot.events ?? []).map(e => ({...e, host})))
        .sort((a, b) => b.unixMs - a.unixMs || b.host.localeCompare(a.host) || b.sequence - a.sequence);
    table();
    graph();
}

async function poll() {
    if (!paused) {
        const results = await Promise.all(hosts.map(read));
        if (!paused) {
            error = results.includes(false);
            if (!error) {
                reports = hosts.map(host => ({host, data: window["NosGM" + host]}));
                finished = reports.every(r => r.data?.finished);
                lastSync = Date.now();
            }
            render();
            renderStatus();
        }
    }
    if (!finished) setTimeout(poll, 500);
}
$("pause").onclick = () => { paused = !paused; renderStatus(); };
const fields = ["host", "flow", "connection", "kind", "warnings"];
for (const field of fields) $(field).oninput = table;
$("reset").onclick = () => {
    for (const id of fields) {
        if (id === "warnings") $(id).checked = false;
        else $(id).value = "";
    }
    table();
};
// Some browsers disable storage for local reports. Switching still works in memory.
const preference = "NosGM.PacketInspector.language";
let initial = "es";
try { initial = localStorage.getItem(preference); } catch {}
$("language").onchange = () => {
    setLanguage($("language").value);
    try { localStorage.setItem(preference, language); } catch {}
};
setLanguage(initial);
poll();
