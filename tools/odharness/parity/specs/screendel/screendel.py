"""What del() does to client.screen, client.images and other lists that hold the deleted object.
Needs a client (live_client), so it is a skin suite: python -I skin.py screendel"""
from pathlib import Path

HERE = Path(__file__).resolve().parent
C = "live_client"


def build(s):
    s.skin(HERE / "screendel.dmf", window=(860, 700))
    s.dm(f"""
/proc/screendel_reset()
	{C}.screen = list()
	{C}.images = list()

/proc/screendel_hud()
	var/obj/O = new
	O.screen_loc = "1,1"
	return O
""")
    reset = "screendel_reset()"
    hud = "var/obj/O = screendel_hud()"

    # del() of an object in client.screen
    s.body("screen_del", [reset, hud, f"{C}.screen += O", f"var/a = {C}.screen.len", "del(O)"],
           f"list(a, {C}.screen.len, {C}.screen.Find(null), (null in {C}.screen))")
    # Another list still holds it
    s.body("screen_del", [reset, hud, "var/list/keep = list(O, 5)", f"{C}.screen += O", "del(O)"],
           f"list({C}.screen.len, keep.len, keep[1], keep[2])")
    # In the screen twice
    s.body("screen_del", [reset, hud, f"{C}.screen += O", f"{C}.screen += O", f"var/a = {C}.screen.len", "del(O)"],
           f"list(a, {C}.screen.len)")
    # Two objects: the other one stays, in its place
    s.body("screen_del", [reset, hud, "var/obj/P = screendel_hud()", "P.name = \"p\"", f"{C}.screen += O",
                          f"{C}.screen += P", "del(O)"],
           f"list({C}.screen.len, {C}.screen[1] == P, {C}.screen.Find(P))")
    s.body("screen_del", [reset, hud, "var/obj/P = screendel_hud()", "P.name = \"p\"", f"{C}.screen += P",
                          f"{C}.screen += O", f"{C}.screen += P", "del(O)"],
           f"list({C}.screen.len, {C}.screen[1] == P, {C}.screen[2] == P)")
    # Deleted in a later tick
    s.body("screen_del", [reset, hud, f"{C}.screen += O", "sleep(1)", "del(O)", "sleep(1)"],
           f"list({C}.screen.len)")
    # An object in the screen and in the mob's contents
    s.body("screen_del", [reset, hud, f"O.loc = {C}.mob", f"{C}.screen += O", "del(O)"],
           f"list({C}.screen.len, {C}.mob.contents.len)")
    # Only the screen holds it: it is not collected
    s.body("screen_gc", [reset, f"{C}.screen += screendel_hud()", f"var/r = \"\\ref[{C}.screen[1]]\"", "sleep(1)"],
           f"list({C}.screen.len, !isnull(locate(r)))")
    # Removed from the screen and with no other reference: collected
    s.body("screen_gc", [reset, hud, f"{C}.screen += O", "var/r = \"\\ref[O]\"", f"{C}.screen -= O", "O = null",
                         "sleep(1)"],
           f"list({C}.screen.len, isnull(locate(r)))")

    # client.images
    img = "var/image/I = image('test.dmi', locate(1, 1, 1), \"solid\")"
    s.body("images_del", [reset, img, f"{C}.images += I", f"var/a = {C}.images.len", "del(I)"],
           f"list(a, {C}.images.len, {C}.images.Find(null))")
    s.body("images_del", [reset, img, "var/image/J = image('test.dmi', locate(1, 1, 1), \"grad\")",
                          f"{C}.images += I", f"{C}.images += J", "del(I)"],
           f"list({C}.images.len, {C}.images[1] == J)")
    s.body("images_del", [reset, img, f"{C}.images += I", f"{C}.images += I", "del(I)"],
           f"list({C}.images.len)")
    s.body("images_dup", [reset, img, f"{C}.images += I", f"{C}.images += I", f"var/a = {C}.images.len",
                          f"{C}.images -= I"],
           f"list(a, {C}.images.len)")
    s.body("screen_dup", [reset, hud, f"{C}.screen += list(O, O)", f"var/a = {C}.screen.len", f"{C}.screen -= O"],
           f"list(a, {C}.screen.len)")
    s.body("screen_dup", [reset, hud, f"{C}.screen = list(O, O)"], f"list({C}.screen.len)")

    # Other lists, for comparison
    s.body("list_del", [hud, "var/list/L = list(O, 1, O)", "del(O)"], "list(L.len, L[1], L[3])")
    s.body("contents_del", ["var/obj/A = parity_track(new /obj(locate(1, 1, 1)))", "var/obj/O = new(A)",
                            "var/obj/P = new(A)", "del(O)"],
           "list(A.contents.len, A.contents[1] == P, A.contents.Find(null))")
    s.body("vis_del", ["var/obj/A = parity_track(new /obj(locate(1, 1, 1)))", "var/obj/O = new",
                       "var/obj/P = new", "A.vis_contents += O", "A.vis_contents += P", "del(O)"],
           "list(A.vis_contents.len, A.vis_contents[1] == P)")
    s.body("vis_del", ["var/obj/A = parity_track(new /obj(locate(1, 1, 1)))", "var/obj/O = new",
                       "A.vis_contents += O", "var/list/V = A.vis_contents", "del(O)"],
           "list(V.len, A.vis_contents.len)")
    s.case("screen_end", f"{C}.screen.len + {C}.images.len")
