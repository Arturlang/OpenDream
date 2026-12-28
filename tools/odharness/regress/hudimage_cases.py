"""client.images the way TGMC's data HUDs use them."""
import time


def run_hudimages(case, golden, odh, Probe, ProbeError):
    """scenes/hudimages: images on atoms the client doesn't have yet must appear once it sees them"""
    p = Probe("odprobe")
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", p.cvar)
    fails = []

    def expect(what, want):
        """The images drawn, each with the atom under it"""
        got, end = None, time.time() + 6
        while time.time() < end and got != want:
            sprites = p.screen()["sprites"]
            got = {}
            for sprite in sprites:
                name = sprite.get("name") or ""
                if name.startswith("hud_"):
                    got[name] = got.get(name, 0) + 1
            time.sleep(0.05)
        if got != want:
            fails.append(f"{case}: {what}: images drawn {got}, want {want}")

    try:
        p.wait_ready()
        time.sleep(1)  # The scene changes the images half a second after login
        p.command("order")
        expect("an order made beside the player", {"hud_order": 1})
        p.command("bare")
        expect("an image on an obj with no icon", {"hud_order": 1, "hud_bare": 1})
        p.command("watch")
        expect("eye on a mob of another level, which the client holds once", {"hud_watched refs+1": 1})
        p.command("stopwatch")
        expect("eye back", {"hud_order": 1, "hud_bare": 1})
        p.command("gofar")
        far = {"hud_plain": 1, "hud_again": 1, "hud_from": 1}
        expect("at the far mobs", far)
        p.command("gonear")
        expect("back at the order", {"hud_order": 1, "hud_bare": 1})
        # The distant mobs are deleted here and recreated as new entities
        deleted = p.send("statethrow")["full_deleted"]
        p.send("statethrow", "full")
        end = time.time() + 6
        while time.time() < end and p.send("statethrow")["full_deleted"] == deleted:
            time.sleep(0.05)
        if p.send("statethrow")["full_deleted"] == deleted:
            fails.append(f"{case}: the full state deleted no entities")
        p.command("gofar")
        expect("at the far mobs after a full state", far)
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails
