"use strict";
const $ = id => document.getElementById(id);
const hosts = ["Login", "World"];
const numeric = new Intl.NumberFormat("es-DO");
const time = ms => new Date(ms).toISOString().slice(11, 23);
const flow = {IN: "Entrada", OUT: "Salida", INFO: "Aviso"};
let paused = false, finished = false, error = false, lastSync = 0, rows = [], lost = 0;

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

function status() {
    const label = paused ? "En pausa" : error ? "Faltan archivos del informe" : finished ? "Prueba finalizada" :
        rows.length ? "En vivo" : "Esperando datos";
    if ($("status").textContent !== label) $("status").textContent = label;
    $("status").className = error ? "error" : paused || finished || !rows.length ? "" : "live";
    $("pause").disabled = finished;
    $("pause").textContent = paused ? "Reanudar" : "Pausar";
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
    $("scale").textContent = "Máximo de " + peak + " eventos/s";
    $("end").textContent = time(end * 1000).slice(0, 8) + " UTC";
    $("bars").replaceChildren(...buckets.map((counts, i) => {
        const bar = document.createElement("div");
        bar.title = time((end - 59 + i) * 1000).slice(0, 8) + " UTC · " +
            counts[0] + " entradas · " + counts[1] + " salidas · " + counts[2] + " alertas";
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
    $("counter").textContent = visible.length + " de " + rows.length +
        (lost ? " · " + numeric.format(lost) + " anteriores reemplazados" : "");
    $("empty").hidden = visible.length > 0;
    $("empty").textContent = error ? "Abre el informe junto a Login.js y World.js." :
        !rows.length && !finished ? "Esperando que comience la prueba local…" : "Ningún evento coincide con estos filtros.";
    $("events").replaceChildren(...visible.map(e => {
        const tr = document.createElement("tr");
        if (e.alert) tr.className = "alert";
        const cells = [time(e.unixMs), e.host, "#" + e.connection, e.alert ? "Alerta" : flow[e.direction],
            e.kind, e.bytes ? numeric.format(e.bytes) : "—"];
        cells.forEach((value, index) => {
            const td = tr.insertCell();
            td.textContent = value;
            if (index === 3 && !e.alert) td.className = e.direction.toLowerCase();
        });
        return tr;
    }));
}

function update() {
    const reports = hosts.map(host => ({host, data: window["NosGM" + host]}));
    finished = reports.every(r => r.data?.finished);
    const total = key => reports.reduce((sum, r) => sum + (r.data?.snapshot[key] ?? 0), 0);
    for (const key of ["frames", "writes", "noReplies", "alerts"]) $(key).textContent = numeric.format(total(key));
    $("bytesIn").textContent = numeric.format(total("bytesIn")) + " B de entrada";
    $("bytesOut").textContent = numeric.format(total("bytesOut")) + " B de salida";
    lost = total("overwritten");
    rows = reports.flatMap(({host, data}) => (data?.snapshot.events ?? []).map(e => ({...e, host})))
        .sort((a, b) => b.unixMs - a.unixMs || b.host.localeCompare(a.host) || b.sequence - a.sequence);
    lastSync = Date.now();
    table();
    graph();
}

async function poll() {
    if (!paused) {
        const results = await Promise.all(hosts.map(read));
        if (!paused) {
            error = results.includes(false);
            if (!error) update();
            else table();
            status();
        }
    }
    if (!finished) setTimeout(poll, 500);
}
$("pause").onclick = () => { paused = !paused; status(); };
const fields = ["host", "flow", "connection", "kind", "warnings"];
for (const field of fields) $(field).oninput = table;
$("reset").onclick = () => {
    for (const id of fields) {
        if (id === "warnings") $(id).checked = false;
        else $(id).value = "";
    }
    table();
};
poll();
