// Workloads. Keep each case small and independent; names are what perf.py prints and --only matches.

/datum/perf_thing
	var/value = 1
	var/a
	var/b
	var/c
	var/d
	var/e

/datum/perf_thing/New(n)
	if(n)
		a = n; b = "x"; c = 2; d = null; e = 3

/datum/perf_lists
	var/list/a = list()
	var/list/b = list()
	var/list/c = list()
	var/list/d = new/list()
	var/list/e = list()

/datum/perf_thing/proc/get()
	return value

// src var reads and writes inside a proc
/datum/perf_thing/proc/bump()
	value = value + c
	a = value
	return b

// RW generateonmob() for two dirs: a mask icon(file, state, dir) for each, scale, overlay, then a file
/proc/perf_inhand_two_dirs()
	var/icon/R = icon('test.dmi', "empty")
	var/icon/B = icon('test.dmi', "grad")
	for(var/d in list(NORTH, SOUTH))
		var/icon/H = icon(B)
		H.Blend(icon('test.dmi', "dirs4", d), ICON_MULTIPLY)
		H.Scale(16, 16)
		R.Blend(H, ICON_OVERLAY, 5, 5)
	return fcopy_rsc(R)

// Puts THING in the var "plain" of the first COUNT holders (each holder is one more reference)
/proc/perf_refs(list/holders, thing, count)
	for(var/i in 1 to count)
		var/obj/perf_obj/H = holders[i]
		H.plain = thing

// A new list with the first COUNT keys set to their index
/proc/perf_assoc_fill(list/keys, count)
	var/list/L = list()
	for(var/i in 1 to count)
		L[keys[i]] = i
	return L

/proc/perf_list_fill(count)
	var/list/L = list()
	for(var/i in 1 to count)
		L += i
	return L

/proc/perf_first(list/L)
	for(var/n in L)
		return n

// Real game types sit 6-8 levels deep and inherit most procs
/datum/perf_thing/a/b/c/d/e/f/g

/obj/perf_obj
	icon = 'test.dmi'
	icon_state = "solid"
	var/plain = 1

/mob/perf_mob

/turf/perf_wall
	opacity = 1

/obj/perf_door
	opacity = 1

// z 2: walls in a fixed pattern and 16 mobs, for the view cases. Returns the center.
// clutter: objs on each floor turf (TGMC turfs hold cables, pipes, decals and lighting objects)
/proc/perf_view_map(z = 2, clutter = 0)
	if(world.maxz < z)
		world.maxz = z
	for(var/x in 1 to world.maxx)
		for(var/y in 1 to world.maxy)
			if((x * 7 + y * 13) % 11 == 0)
				new /turf/perf_wall(locate(x, y, z))
			else
				for(var/i in 1 to clutter)
					new /obj/perf_obj(locate(x, y, z))
	for(var/i in 1 to 16)
		new /mob/perf_mob(locate(3 + (i * 5) % 15, 3 + (i * 3) % 15, z))
	return new /obj/perf_obj(locate(10, 10, z))

/proc/perf_noop(a, b)
	return a

/proc/perf_throw()
	throw EXCEPTION("x")

// BYOND does not take try/catch braces inside a macro argument
/proc/perf_try()
	try
		perf_throw()
	catch(var/exception/E)
		return E

/proc/perf_mem_cases()
	var/turf/T = locate(1, 1, 1)
	// Cost of the holding list alone. perf.py takes it off the other cases.
	PERF_MEM("_slots", 100000, null)
	PERF_MEM("datum, no vars set", 100000, new /datum/perf_thing)
	PERF_MEM("datum, 5 vars set", 100000, new /datum/perf_thing(__i))
	PERF_MEM("deep datum", 100000, new /datum/perf_thing/a/b/c/d/e/f/g)
	PERF_MEM("list, empty", 100000, list())
	PERF_MEM("list, 10 numbers", 100000, list(1, 2, 3, 4, 5, 6, 7, 8, 9, 10))
	PERF_MEM("assoc list, 5 keys", 100000, list("a" = 1, "b" = 2, "c" = 3, "d" = 4, "e" = 5))
	PERF_MEM("text, unique 24 chars", 100000, "perf_text_[__i]_abcdefghij")
	PERF_MEM("matrix", 100000, matrix())
	PERF_MEM("obj, null loc", 50000, new /obj/perf_obj)
	PERF_MEM("obj on turf", 20000, new /obj/perf_obj(T))
	PERF_MEM("obj, unique appearance", 20000, perf_unique_obj(__i))
	PERF_MEM("obj with 1 overlay", 20000, perf_overlay_obj())
	PERF_MEM("image", 50000, image('test.dmi', "solid"))
	PERF_MEM("mob, null loc", 20000, new /mob/perf_mob)

/proc/perf_unique_obj(i)
	var/obj/perf_obj/O = new
	O.icon_state = "s[i]"
	return O

/proc/perf_overlay_obj()
	var/obj/perf_obj/O = new
	O.overlays += image('test.dmi', "grad")
	return O

/proc/perf_time_cases()
	var/list/L = list()
	for(var/i in 1 to 1000)
		L += "item[i]"
	var/list/assoc = list()
	for(var/i in 1 to 1000)
		assoc["key[i]"] = i
	var/list/nums = list()
	for(var/i in 1 to 100)
		nums += rand(1, 1000)
	var/list/nums10 = nums.Copy(1, 11)
	var/list/things = list()
	for(var/i in 1 to 100)
		things += new /datum/perf_thing
	var/datum/perf_thing/D2 = things[50]
	var/list/bigthings = list()
	for(var/i in 1 to 20000)
		bigthings += new /datum/perf_thing
	var/datum/perf_thing/BigFirst = bigthings[1]
	var/datum/perf_thing/Missing = new
	var/obj/perf_obj/Box = new
	var/turf/BoxT = locate(15, 15, 1)
	for(var/i in 1 to 20)
		new /obj/perf_obj(Box)
		new /obj/perf_obj(BoxT)
	// 20 objs and 3 mobs: an obj that comes in goes before the mobs
	var/turf/Crowd = locate(1, 15, 1)
	for(var/i in 1 to 20)
		new /obj/perf_obj(Crowd)
	for(var/i in 1 to 3)
		new /mob/perf_mob(Crowd)
	var/datum/perf_thing/D = new
	var/datum/perf_thing/a/b/c/d/e/f/g/Deep = new
	var/obj/perf_obj/O = new(locate(10, 10, 1))
	var/obj/perf_obj/Mover = new(locate(5, 5, 1))
	var/obj/perf_obj/Hopper = new
	var/mob/perf_mob/MobHopper = new
	var/icon/I = icon('test.dmi', "grad")
	var/image/Img = image('test.dmi', "solid")
	var/matrix/M = matrix()
	var/regex/R = regex("b(\\w+)")
	var/json = json_encode(list("a" = list(1, 2, 3), "b" = "text", "c" = list("x" = 1.5)))
	var/x
	var/y = 12345

	// Interpreter
	PERF("arithmetic", x = (y * 3 + 7) / 2)
	PERF("proc call", x = perf_noop(1, 2))
	PERF("datum proc call", x = D.get())
	PERF("deep datum proc call", x = Deep.get())
	PERF("datum var read", x = D.value)
	PERF("datum var write", D.value = y)
	PERF("istype", x = istype(D, /datum/perf_thing))
	PERF("for in list (100)", for(var/n in nums) x = n)
	PERF("try/catch throw", x = perf_try())
	PERF("src var proc", x = D.bump())
	PERF("deep datum var read", x = Deep.value)
	PERF("obj plain var read", x = O.plain)
	PERF("obj plain var write", O.plain = y)
	PERF("atom var read x", x = O.x)
	PERF("atom var read loc", x = O.loc)
	PERF("atom var read name", x = O.name)
	PERF("var read in loop (100)", for(var/n in 1 to 100) x = D.value)
	PERF("for in list (10)", for(var/n in nums10) x = n)
	PERF("for in list (1000)", for(var/n in L) x = n)
	PERF("for typed in list (100)", for(var/datum/perf_thing/T in things) x = T)
	PERF("for in list break (1000)", x = perf_first(L))
	PERF("for in contents (20)", for(var/obj/C in Box) x = C)
	PERF("for in turf (20)", for(var/obj/C in BoxT) x = C)
	PERF("tick_usage read", x = world.tick_usage)
	PERF("world.time read", x = world.time)
	PERF("world.cpu read", x = world.cpu)
	PERF("timeofday read", x = world.timeofday)
	PERF("list remove mid (1000)", L -= "item500"; L += "item500")
	PERF("list remove obj (100)", things -= D2; things += D2)
	// tg: GLOB.starlight -= src, turfs_by_zlevel[z] -= T on lists of many turfs
	PERF("list -= missing obj (20000)", bigthings -= Missing)
	PERF("list -= first obj (20000)", bigthings -= BigFirst; bigthings.Insert(1, BigFirst))
	PERF("list append obj", things += D2; things.len--)

	// Objects
	PERF("new/del datum", x = new /datum/perf_thing)
	PERF("new/del deep datum", x = new /datum/perf_thing/a/b/c/d/e/f/g)
	PERF("new datum, explicit del", del(new /datum/perf_thing))
	PERF("new/del obj on turf", del(new /obj/perf_obj(locate(3, 3, 1))))
	PERF("new/del obj, null loc", del(new /obj/perf_obj))
	PERF("obj loc to turf and back", Hopper.loc = locate(7, 7, 1); Hopper.loc = null)
	// TGMC's /mob/oranges_ear: an invisible mob put on a turf for one hearers() call, then taken off
	PERF("mob loc to turf and back", MobHopper.loc = locate(7, 8, 1); MobHopper.loc = null)
	PERF("obj loc turf to turf", Hopper.loc = locate(7, 7, 1); Hopper.loc = locate(8, 7, 1))
	PERF("obj loc into obj and out", Hopper.loc = O; Hopper.loc = null)
	PERF("obj loc to crowded turf and back", Hopper.loc = Crowd; Hopper.loc = null)
	PERF("mob loc to crowded turf and back", MobHopper.loc = Crowd; MobHopper.loc = null)
	PERF("for in crowded turf (23)", for(var/atom/movable/C in Crowd) x = C)
	PERF("hearers(7) with a mob on a turf", MobHopper.loc = locate(9, 9, 1); x = hearers(7, locate(10, 10, 1)); MobHopper.loc = null)

	// Text
	PERF("string interpolate", x = "a[y]b")
	PERF("copytext", x = copytext("#a1b2c3ff", 1, 8))
	PERF("findtext", x = findtext("the quick brown fox jumps", "jumps"))
	PERF("replacetext", x = replacetext("the quick brown fox", "o", "0"))
	PERF("splittext", x = splittext("a,b,c,d,e,f,g,h", ","))
	PERF("jointext (100)", x = jointext(nums, ","))
	var/list/words = list()
	for(var/i in 1 to 100)
		words += "word[i]"
	PERF("jointext text (100)", x = jointext(words, ", "))
	var/word = "some text"
	PERF("string interpolate text", x = "a [word] b")
	PERF("num2text", x = num2text(123.456))
	PERF("text2num", x = text2num("123.456"))
	PERF("html_encode", x = html_encode("<b>a & b</b>"))
	PERF("url_encode", x = url_encode("a b&c=d"))
	PERF("params2list", x = params2list("a=1&b=2&c=3"))
	PERF("regex find", x = R.Find("abc abd abe"))
	// Text that changes, so a cache of the last result does not count
	PERF("md5", x = md5("hello world [y++]"))
	PERF("json_encode", x = json_encode(list("a" = list(1, 2, 3), "b" = "text")))
	PERF("json_decode", x = json_decode(json))

	// Lists
	PERF("list in (1000)", x = ("item999" in L))
	PERF("assoc lookup", x = assoc["key500"])
	PERF("assoc write", assoc["key500"] = y)
	// A new list(), then L[key] = value for N keys (TGMC builds many such lists a tick)
	var/list/keys = list()
	for(var/i in 1 to 100)
		keys += "k[i]"
	PERF("assoc fill 0 keys", x = list())
	PERF("assoc fill 2 keys", x = perf_assoc_fill(keys, 2))
	PERF("assoc fill 5 keys", x = perf_assoc_fill(keys, 5))
	PERF("assoc fill 12 keys", x = perf_assoc_fill(keys, 12))
	var/list/twelve = perf_assoc_fill(keys, 12)
	PERF("assoc lookup in 12 keys, the last", x = twelve["k12"])
	PERF("assoc lookup in 12 keys, a miss", x = twelve["other"])
	PERF("assoc fill 20 keys", x = perf_assoc_fill(keys, 20))
	PERF("assoc fill 100 keys", x = perf_assoc_fill(keys, 100))
	PERF("list add/remove", L += "z"; L -= "z")
	PERF("list copy (100)", x = nums.Copy())
	PERF("list Find (100)", x = nums.Find(-1))
	PERF("list index read", x = nums[50])
	PERF("list index write", nums[50] = y)
	PERF("list fill 1", x = perf_list_fill(1))
	PERF("list fill 5", x = perf_list_fill(5))
	PERF("list fill 100", x = perf_list_fill(100))
	PERF("list Insert and Cut at 1 (100)", nums.Insert(1, y); nums.Cut(1, 2))
	PERF("list + list (10)", x = nums10 + nums10)
	PERF("list empty and refill", nums10.len = 0; for(var/n in 1 to 10) nums10 += n)
	PERF("list literal (10)", x = list(1, 2, 3, 4, 5, 6, 7, 8, 9, 10))
	PERF("new/del datum with 5 empty list vars", x = new /datum/perf_lists)
	PERF("empty list var made on use", var/datum/perf_lists/DL = new; DL.a += 1)
	// "if(x in L) L -= x" and "if(!(x in L)) L += x", as SS13 code does on long lists
	PERF("list in, -=, += (1000)", if("item500" in L) L -= "item500"; if(!("item500" in L)) L += "item500")
	PERF("list in, -=, += obj (100)", if(D2 in things) things -= D2; if(!(D2 in things)) things += D2)

	// Map and appearances
	PERF("locate xyz", x = locate(5, 5, 1))
	PERF("view(5)", x = view(5, O))
	PERF("range(3)", x = range(3, O))
	var/obj/perf_obj/VC = perf_view_map()
	var/obj/perf_door/Door = new(locate(12, 10, 2))
	PERF("view(7), walls", x = view(7, VC))
	PERF("range(7), walls", x = range(7, VC))
	PERF("hearers(7), walls, 16 mobs", x = hearers(7, VC))
	PERF("viewers(5), walls, 16 mobs", x = viewers(5, VC))
	PERF("ohearers(7), walls, 16 mobs", x = ohearers(7, VC))
	// The map changes before each call, so nothing kept from the last call can be used
	PERF("view(7), opacity flip each call", Door.opacity = !Door.opacity; x = view(7, VC))
	PERF("hearers(7), opacity flip each call", Door.opacity = !Door.opacity; x = hearers(7, VC))
	var/obj/perf_obj/CC = perf_view_map(3, 6)
	var/mob/perf_mob/Walker = locate(/mob/perf_mob) in range(7, CC)
	var/turf/WalkA = Walker.loc
	var/turf/WalkB = locate(WalkA.x + 1, WalkA.y, 3)
	PERF("view(7), walls, 6 objs a turf", x = view(7, CC))
	// One mob in range moves before each call, so its view is new each time
	PERF("hearers(7), 6 objs a turf, a mob moves", Walker.loc = (Walker.loc == WalkA ? WalkB : WalkA); x = hearers(7, CC))
	PERF("get_dist", x = get_dist(O, Mover))
	PERF("step there and back", step(Mover, EAST); step(Mover, WEST))
	PERF("icon_state change", O.icon_state = (O.icon_state == "solid" ? "grad" : "solid"))
	PERF("image var change", Img.pixel_x = (Img.pixel_x ? 0 : 4))
	var/mutable_appearance/MA = new
	MA.icon_state = "solid"
	PERF("mutable_appearance var read", x = MA.icon_state; x = MA.layer)
	PERF("new image", x = image('test.dmi', "solid"))
	PERF("color change", O.color = (O.color == "#ff0000" ? "#00ff00" : "#ff0000"))
	// tg lighting: lighting_object/update() sets a 20-number color matrix, light_source turns turf luminosity up and back
	PERF("color matrix set (tg lighting)", y++; O.color = list(y % 7 / 7, 0.1, 0.2, 0, 0.3, 0.4, 0.5, 0, 0.6, 0.7, 0.8, 0, 0.9, 1, 0.1, 0, 0, 0, 0, 1))
	var/turf/LumT = VC.loc
	PERF("turf luminosity up and back", LumT.luminosity = 5; LumT.luminosity = 0)
	PERF("for turf in view(5, turf) (tg lighting)", for(var/turf/LT in view(5, LumT)) x = LT)
	PERF("overlay add/remove", O.overlays += "grad"; O.overlays.Cut())
	PERF("transform set", O.transform = turn(M, y++ % 360))
	PERF("animate pixel_x", animate(O, pixel_x = (y++ % 2) * 4, time = 2))
	PERF("matrix multiply", x = M * M)
	PERF("rgb", x = rgb(10, 20, 30))
	PERF("icon GetPixel", x = I.GetPixel(5, 5))
	// TGMC builds mob icons this way: a blend of two runtime icons, then the result on an image
	var/icon/Base = icon('test.dmi', "solid")
	PERF("icon blend of icons", var/icon/B = icon(Base); B.Blend(I, ICON_OVERLAY))
	PERF("icon blend to image", var/icon/B2 = icon(Base); B2.Blend(I, ICON_OVERLAY); x = image(B2))
	// A missing state keeps all the file's states (TGMC blends such icons onto mobs)
	PERF("blend of an all states icon", var/icon/B3 = icon(Base); B3.Blend(icon('test.dmi', "none"), ICON_OVERLAY))
	// RW generateonmob(): an in-hand icon made from an item icon at init, one direction of it
	PERF("inhand icon one state", var/icon/R1 = icon('test.dmi', "empty"); var/icon/H1 = icon(icon('test.dmi', "grad")); H1.Blend(icon('test.dmi', "half"), ICON_MULTIPLY); H1.Scale(6, 6); H1.Flip(EAST); R1.Blend(H1, ICON_OVERLAY, 3, 5); x = fcopy_rsc(R1))
	// The same when the item's state is not in its file: all the file's states
	PERF("inhand icon all states", var/icon/R2 = icon('test.dmi', "empty"); var/icon/H2 = icon(icon('test.dmi', "none")); H2.Blend(icon('test.dmi', "half"), ICON_MULTIPLY); H2.Scale(6, 6); H2.Flip(EAST); R2.Blend(H2, ICON_OVERLAY, 3, 5); x = fcopy_rsc(R2))
	PERF("icon scale all states", var/icon/T1 = icon(icon('test.dmi', "none")); T1.Scale(6, 6))
	PERF("icon fcopy_rsc", var/icon/T4 = icon('test.dmi', "empty"); T4.Blend(rgb(y++ % 256, 0, 0), ICON_ADD); x = fcopy_rsc(T4))
	// RW generateonmob() for two dirs: a mask icon(file, state, dir) for each, scale, overlay, file
	PERF("inhand icon two dir masks", x = perf_inhand_two_dirs())
	// A blend source from a large file (1100x1100): TGMC blends states of big sheets onto its mobs
	PERF("blend of a large file state", var/icon/BL = icon('test.dmi', "solid"); BL.Blend(icon('big.dmi', "big"), ICON_OVERLAY); x = BL.GetPixel(1, 1))
	// One operation, then a read that makes the pixels (OD does the work at the read)
	PERF("icon from file state", x = icon('test.dmi', "grad"))
	PERF("icon copy", x = icon(I))
	PERF("icon Flip + read", var/icon/F1 = icon(I); F1.Flip(EAST); x = F1.GetPixel(5, 5))
	PERF("icon Turn + read", var/icon/F2 = icon(I); F2.Turn(90); x = F2.GetPixel(5, 5))
	PERF("icon Crop + read", var/icon/F3 = icon(I); F3.Crop(2, 2, 20, 20); x = F3.GetPixel(5, 5))
	PERF("icon Shift + read", var/icon/F4 = icon(I); F4.Shift(EAST, 3); x = F4.GetPixel(5, 5))
	PERF("icon Scale up + read", var/icon/F5 = icon(I); F5.Scale(64, 64); x = F5.GetPixel(5, 5))
	PERF("icon SwapColor + read", var/icon/F6 = icon(I); F6.SwapColor(rgb(0, 0, 0), rgb(255, 0, 0)); x = F6.GetPixel(5, 5))
	PERF("icon Insert + read", var/icon/F7 = icon(I); F7.Insert(icon('test.dmi', "half"), "x"); x = F7.GetPixel(5, 5, "x"))
	// TGMC stand_icon: a 30 state, 4 dir sheet, 4 blends (one a new colour each time), then on an image
	var/icon/Sheet = icon('test.dmi', "dirs4")
	for(var/i in 1 to 30)
		Sheet.Insert(icon('test.dmi', "dirs4"), "s[i]")
	var/icon/Eyes = icon('test.dmi', "half")
	PERF("mob sheet blends to image", var/icon/S = icon(Sheet); S.Blend(I, ICON_OVERLAY); S.Blend(Eyes, ICON_OVERLAY); S.Blend(Base, ICON_UNDERLAY); var/icon/C = icon(Eyes); C.Blend(rgb(y++ % 256, 0, 0), ICON_ADD); S.Blend(C, ICON_OVERLAY); x = image(S))

	// Hard del in a large world: BYOND looks for references to the deleted thing. Last: the world keeps 100k objs.
	if(perf_wanted("del "))
		var/list/big = list()
		for(var/i in 1 to 100000)
			var/obj/perf_obj/W = new
			big += W
		var/list/holders = list()
		for(var/i in 1 to 1000)
			holders += big[i * 50]
		PERF("del datum, 0 refs, 100k objs", var/datum/perf_thing/Dl0 = new; del(Dl0))
		PERF("del datum, 10 refs, 100k objs", var/datum/perf_thing/Dl1 = new; perf_refs(holders, Dl1, 10); del(Dl1))
		PERF("del datum, 1000 refs, 100k objs", var/datum/perf_thing/Dl2 = new; perf_refs(holders, Dl2, 1000); del(Dl2))
		PERF("set and clear 1000 refs (no del)", var/datum/perf_thing/Dl3 = new; perf_refs(holders, Dl3, 1000); perf_refs(holders, null, 1000))
		PERF("del obj, 0 refs, 100k objs", var/obj/perf_obj/Ol0 = new; del(Ol0))
		PERF("del obj, 10 refs, 100k objs", var/obj/perf_obj/Ol1 = new; perf_refs(holders, Ol1, 10); del(Ol1))
		PERF("del obj, 1000 refs, 100k objs", var/obj/perf_obj/Ol2 = new; perf_refs(holders, Ol2, 1000); del(Ol2))
		// Two datums that hold each other, dropped with no del: BYOND keeps them (reference counts), .NET collects them
		PERF("drop a datum cycle (no del)", var/datum/perf_thing/C1 = new; var/datum/perf_thing/C2 = new; C1.a = C2; C2.a = C1)
		x = length(big)
