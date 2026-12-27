"""NosGM ResourceStudio. Local, single-user workspace for trusted resources."""
import argparse
import hashlib
import json
import re
import secrets
import shutil
import subprocess
import tempfile
import webbrowser
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

GROUPS = dict(nsmp="sprite", nspp="sprite", nsip="sprite", ns4bb="sprite",
              nstp="texture", nstpu="texture", nstpe="texture", nstc="cell-flag",
              nsmc="animation", nspc="animation", nstu="map", nstg="geometry",
              nstge="geometry", nsgrd="height-grid", nstk="map-neighborhood",
              nspm="sprite-remap", nseff="effect", nsed="effect", nsem="effect",
              nses="effect")
LIMIT = 16 << 20


def digest(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def files(root):
    return sorted(p for p in root.rglob("*") if p.is_file()
                  and p.resolve().is_relative_to(root.resolve()) and not p.is_symlink())


class Project:
    def __init__(self, folder, source, tool):
        self.root = folder
        self.tool = tool
        self.original = folder / source.name
        self.raw = folder / "raw"
        self.history = []
        self.entries = {}
        self.views = {}
        self.result = None
        self.name = source.name
        if not re.fullmatch(r"(?i)(NS[a-z0-9_-]{1,80}\.nos|snd\.pck)", self.name):
            raise ValueError("Selecciona un archivo NS….NOS o snd.pck.")
        if not source.is_file():
            raise ValueError("No se encontró el archivo de origen.")
        shutil.copyfile(source, self.original)
        self.sha = digest(self.original)
        self.family = self.name.lower().split("data")[0]
        self.group = GROUPS.get(self.family)
        self.run("archive", "unpack", self.original, "--out", self.raw)
        self.entries = {str(i): p for i, p in enumerate(files(self.raw))}
        if not self.entries:
            raise ValueError("No hay entradas para explorar.")

    def run(self, *args):
        proc = subprocess.run([self.tool, *args], cwd=self.root, timeout=180,
                              capture_output=True, text=True, errors="replace")
        if proc.returncode:
            raise ValueError(proc.stderr[-1500:] or "TaleTool no completó la operación.")

    def info(self):
        return dict(name=self.name, sha=self.sha, group=self.group,
                    entries=[[k, p.relative_to(self.raw).as_posix(), p.stat().st_size]
                             for k, p in self.entries.items()])

    def decode(self, key):
        src = self.entries[key]
        if key not in self.views:
            if not self.group or src.suffix.lower() != ".bin":
                return []
            work = Path(tempfile.mkdtemp(dir=self.root))
            if self.group == "cell-flag":
                target = work / "grid.png"
                self.run("cell-flag", "export-png", src, "--out", target)
            else:
                ext = ".png" if self.family == "ns4bb" else (
                    "" if self.group in ("sprite", "texture") else ".json")
                target = work / ("asset" + ext)
                self.run(self.group, "unpack", src, "--out", target)
            parts = [p for p in files(work) if p.suffix.lower() in (".png", ".json")]
            self.views[key] = target, parts
        target, parts = self.views[key]
        return [[p.name, self.group != "cell-flag" and
                 (p.suffix.lower() == ".png" or p == target)] for p in parts]

    def save(self, key, index, data):
        target, parts = self.views[key]
        part = parts[index]
        if not self.decode(key)[index][1] or len(data) > LIMIT:
            raise ValueError("Recurso de solo lectura o demasiado grande.")
        if part.suffix == ".json":
            json.loads(data.decode("utf8"))
        elif not data.startswith(b"\x89PNG\r\n\x1a\n"):
            raise ValueError("PNG no válido.")
        src = self.entries[key]
        snap = Path(tempfile.mkdtemp(dir=self.root))
        shutil.copyfile(src, snap / "previous")
        old = part.read_bytes()
        try:
            part.write_bytes(data)
            out = snap / src.name
            self.run(self.group, "pack", target, "--out", out)
            out.replace(src)
        except Exception:
            part.write_bytes(old)
            raise
        self.history.append((key, snap / "previous"))
        self.result = None

    def undo(self):
        if not self.history:
            raise ValueError("No hay cambios guardados.")
        key, backup = self.history[-1]
        backup.replace(self.entries[key])
        self.history.pop()
        self.views.pop(key, None)
        self.result = None
        return key

    def build(self):
        folder = Path(tempfile.mkdtemp(dir=self.root))
        out = folder / self.name
        options = []
        if self.name.lower() == "snd.pck":
            options = ["--type", "sound"]
        elif (self.raw / "text-archive.json").exists():
            options = ["--type", "text"]
        else:
            if not self.name.lower().endswith("data.nos"):
                raise ValueError("Reconstrucción limitada a contenedores sin fragmentar.")
            options = ["--chunking", "single"]
        self.run("archive", "pack", self.raw, "--out", out, *options)
        check = folder / "check"
        self.run("archive", "unpack", out, "--out", check)

        def inventory(base):
            return {p.relative_to(base): digest(p) for p in files(base)}

        if not out.is_file() or inventory(self.raw) != inventory(check):
            raise ValueError("La segunda extracción no coincide. Exportación cancelada.")
        self.result = out
        return digest(out)


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, value, status=200):
        is_file = isinstance(value, Path)
        if is_file:
            size = value.stat().st_size
            mime = "application/octet-stream"
        else:
            html = isinstance(value, bytes)
            data = value if html else json.dumps(value).encode()
            mime = "text/html" if html else "application/json"
            size = len(data)
        self.send_response(status)
        self.send_header("Content-Type", mime + ("; charset=utf-8" if not is_file else ""))
        self.send_header("Content-Length", str(size))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("Content-Security-Policy", "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src blob:; connect-src 'self'; frame-ancestors 'none'")
        if is_file:
            self.send_header("Content-Disposition", "attachment")
        self.end_headers()
        if is_file:
            with value.open("rb") as f:
                shutil.copyfileobj(f, self.wfile)
        else:
            self.wfile.write(data)

    def do_GET(self):
        try:
            response = self.route()
        except Exception as exc:
            self.reply({"error": str(exc)}, 400)
        else:
            self.reply(response)

    do_POST = do_GET

    def route(self):
        srv = self.server
        url = urlsplit(self.path)
        if self.headers.get("Host") != srv.host or not url.path.startswith(srv.prefix):
            raise ValueError("Sesión no válida.")
        op = url.path[len(srv.prefix):]
        query = parse_qs(url.query)
        key = query.get("k", [""])[0]
        index = int(query.get("i", ["0"])[0])
        p = srv.project
        if self.command == "POST":
            if self.headers.get("Origin") != "http://" + srv.host:
                raise ValueError("Origen no válido.")
            if op == "save":
                length = int(self.headers.get("Content-Length", "0"))
                if not 0 < length <= LIMIT:
                    raise ValueError("Límite de edición de 16 MiB.")
                p.save(key, index, self.rfile.read(length))
                return True
            if op == "undo":
                return p.undo()
            if op == "build":
                return p.build()
        elif op == "":
            return Path(__file__).with_name("studio.html").read_bytes()
        elif op == "info":
            return p.info()
        elif op == "view":
            return p.decode(key)
        elif op == "part":
            return p.views[key][1][index]
        elif op == "raw":
            return p.entries[key]
        elif op == "original":
            return p.original
        elif op == "result" and p.result:
            return p.result
        raise ValueError("Operación no disponible.")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("archive", type=Path, nargs="?")
    parser.add_argument("--tool", type=Path)
    args = parser.parse_args()
    tool = args.tool or shutil.which("taletool")
    if not tool:
        parser.error("Instala taletool en PATH o indica --tool RUTA.")
    if not args.archive:
        from tkinter import Tk, filedialog
        root = Tk()
        root.withdraw()
        chosen = filedialog.askopenfilename(title="NosGM · Abrir archivo .NOS o snd.pck")
        root.destroy()
        if not chosen:
            return
        args.archive = Path(chosen)
    with tempfile.TemporaryDirectory(prefix="nosgm-") as tmp, HTTPServer(("127.0.0.1", 0), Handler) as server:
        server.project = Project(Path(tmp), args.archive, Path(tool).resolve(strict=True))
        server.host = "127.0.0.1:" + str(server.server_port)
        server.prefix = "/" + secrets.token_hex(24) + "/"
        url = "http://" + server.host + server.prefix
        print(url, "\nCtrl+C para cerrar y borrar la copia temporal.", flush=True)
        webbrowser.open(url)
        try:
            server.serve_forever()
        except KeyboardInterrupt:
            pass


if __name__ == "__main__":
    main()
