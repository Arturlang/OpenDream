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
        p.command("gonear")
        p.command("newbody")
        expect("in another body", {"hud_order": 1, "hud_bare": 1})
        p.command("gofar")
        expect("in another body, at the far mobs", far)
        p.command("newbody_clears")
        expect("in a body that empties client.images at login", {})
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    return fails


def run_watcheye(case, golden, odh, Probe, ProbeError):
    """scenes/watcheye: two clients. One looks through the other player's mob, and both can use the same one as their eye"""
    one, two = Probe("odprobe", timeout=10), Probe("odprobeB", timeout=10)
    odh("scene", case, 320, 320, "--od-only", "--wait", 0, "--cvar", one.cvar)
    fails = []

    def expect(what, p, want):
        """The atom drawn in the middle of the client's map"""
        got, end = None, time.time() + 6
        while time.time() < end and got != want:
            try:
                s = p.screen()
            except ProbeError:  # Not joined yet
                time.sleep(0.2)
                continue
            got = next((sprite["name"] for sprite in s["sprites"] if sprite.get("name") in ("player1", "player2", "npc")
                        and sprite["x"] * 2 + 32 == s["width"] and sprite["y"] * 2 + 32 == s["height"]), None)
            time.sleep(0.05)
        if got != want:
            fails.append(f"{case}: {what}: {got} in the middle, want {want}")

    try:
        one.wait_ready()
        odh("od-client", ".", "--scene", "--second", "--username", "Player2", "--no-wait", "--cvar", two.cvar)
        two.wait_ready()
        expect("start, client 1", one, "player1")
        expect("start, client 2", two, "player2")
        one.command("watch player2")
        expect("client 1 watches player 2", one, "player2")
        expect("client 2 is watched", two, "player2")
        two.command("walkoff")
        time.sleep(1.5)
        expect("client 1 after player 2 walked", one, "player2")
        one.command("watch npc")
        two.command("watch npc")
        expect("client 1 and 2 watch one mob, client 1", one, "npc")
        expect("client 1 and 2 watch one mob, client 2", two, "npc")
        two.command("stopwatch")
        expect("client 2 stops", two, "player2")
        two.command("become")
        expect("client 2 is in the watched mob", two, "npc")
        expect("client 1 still watches it", one, "npc")
        one.command("stopwatch")
        expect("client 1 stops", one, "player1")
        expect("client 2 after client 1 stopped", two, "npc")
        one.command("watch npc")
        expect("client 1 watches again", one, "npc")
        one.command(".reconnect")
        expect("client 1 joined again while it watched", one, "player1")
    except ProbeError as e:
        fails.append(f"{case}: probe: {e}")
    finally:
        try:
            odh("stop", "od-client2")
        except RuntimeError:
            pass
    return fails
