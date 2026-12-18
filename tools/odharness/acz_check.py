"""Made icons in the resource package (ACZ). A made icon's PNG is made only when first needed; the package must still
hold the right bytes. Starts scenes/lazyacz on its own server with the status host on, fetches /manifest.txt, then
has the world write each icon's file and compares its BLAKE2b hash with the manifest's line for Rsc/<id>.
python -I acz_check.py      (uses ODH_SLOT for the ports; prints PASS or FAIL, exit code 0 or 1)"""
import hashlib, os, subprocess, sys, time, urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
OD = Path(os.environ.get("OD_ROOT", HERE.parents[1]))
sys.path.insert(0, str(HERE / "parity"))
sys.path.insert(0, str(HERE))
from topic import topic  # noqa: E402
import odh  # noqa: E402

SLOT = int(os.environ.get("ODH_SLOT", "0"))
PORT, STATUS, TOPIC = (p + 40 * SLOT for p in (26415, 26416, 26417))
scene = HERE / "scenes" / "lazyacz"
log = HERE / "out" / "acz_check_server.log"


def fail(msg):
    print(f"FAIL acz_check: {msg} (server log {log})")
    sys.exit(1)


t0 = time.time()
# Only a server with a client zip beside it ("hybrid ACZ", as a release) puts runtime files in the package; a
# development build makes the package from the source folders ("magic ACZ") with no runtime files at all.
if not (OD / "bin/Content.Server/Content.Client.zip").exists():
    print(f"SKIP acz_check: no {OD / 'bin/Content.Server/Content.Client.zip'}. Run it with OD_ROOT=<a copy of the build "
          "with any Content.Client.zip in bin/Content.Server> or on a release.")
    sys.exit(0)
for f in list(scene.glob("acz_*")):
    f.unlink()
r = subprocess.run([str(OD / "bin/DMCompiler/DMCompiler.exe"), "--suppress-unimplemented", "scene.dme"], cwd=scene,
                   capture_output=True, text=True)
if r.returncode:
    fail("compile: " + r.stdout[-500:])
server = subprocess.Popen([str(OD / "bin/Content.Server/OpenDreamServer.exe"),
                           "--cvar", "net.bindto=127.0.0.1", "--cvar", f"net.port={PORT}",
                           "--cvar", "status.enabled=true", "--cvar", f"status.bind=127.0.0.1:{STATUS}",
                           "--cvar", f"opendream.topic_port={TOPIC}",
                           "--cvar", f"opendream.json_path={scene / 'scene.json'}"],
                          cwd=scene, stdout=open(log, "w"), stderr=subprocess.STDOUT)
try:
    ids_file = scene / "acz_ids.txt"
    while not ids_file.exists():
        if time.time() - t0 > 60 or server.poll() is not None:
            fail("world did not start")
        time.sleep(0.1)
    ids =[line.split()[0] for line in ids_file.read_text().splitlines()]
    manifest = None
    while manifest is None:
        try:
            manifest = urllib.request.urlopen(f"http://127.0.0.1:{STATUS}/manifest.txt", timeout=60).read().decode()
        except OSError:
            if time.time() - t0 > 90:
                fail("no /manifest.txt")
            time.sleep(0.2)
    hashes = {}
    for line in manifest.splitlines()[1:]:
        h, _, path = line.partition(" ")
        hashes[path] = h.upper()
    if topic(TOPIC, "write") is None:
        fail("topic write gave nothing")
    for rid in ids:
        data = (scene / f"acz_{rid}.dmi").read_bytes()
        want = hashlib.blake2b(data, digest_size=32).hexdigest().upper()
        got = hashes.get(f"Rsc/{rid}")
        if got is None:
            fail(f"Rsc/{rid} not in the manifest ({len(hashes)} files; ids {ids}; "
                 f"Rsc entries {sorted(p for p in hashes if p.startswith('Rsc/'))[:12]})")
        if got != want:
            fail(f"Rsc/{rid}: manifest {got[:16]}.., file {want[:16]}..")
    print(f"PASS acz_check: {len(ids)} made icons in the package with the right bytes ({time.time() - t0:.1f} s)")
finally:
    # The host and its server child, waited for
    odh.kill(server.pid)
    server.wait()
    for f in list(scene.glob("acz_*")):
        f.unlink()
