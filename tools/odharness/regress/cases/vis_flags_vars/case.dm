// Turfs, movables and /mutable_appearance have vis_flags, but areas and /image don't

/mutable_appearance/preset
	vis_flags = VIS_HIDE
/obj/preset
	vis_flags = VIS_UNDERLAY
/turf/preset
	vis_flags = VIS_INHERIT_ID
/obj/other
	icon_state = "other"

/proc/get_flags(D)
	try
		var/v = D:vis_flags
		return isnull(v) ? "null" : "[v]"
	catch
		return "runtime"

/proc/set_flags(D, v)
	try
		D:vis_flags = v
	catch
		return "runtime, [get_flags(D)]"
	return get_flags(D)

/proc/in_vars(datum/D)
	return ("vis_flags" in D.vars) ? "in vars" : "not in vars"

/proc/vars_index(datum/D)
	try
		var/v = D.vars["vis_flags"]
		return isnull(v) ? "null" : "[v]"
	catch
		return "runtime"

/proc/make(T)
	switch(T)
		if("MA") return new /mutable_appearance
		if("image") return image(null)
		if("obj") return new /obj(locate(1, 1, 1))
		if("mob") return new /mob(locate(1, 1, 1))
		if("turf") return locate(2, 2, 1)
		if("area") return new /area

/proc/regress_run()
	for(var/T in list("MA", "image", "obj", "mob", "turf", "area"))
		values(T)
	vars_of_types()
	in_appearance()
	as_overlay()
	compare()
	animated()
	set_on_image()
	saved()
	in_vis_contents()

/proc/values(T)
	var/datum/D = make(T)
	regress_log("[T] default", "[get_flags(D)], [in_vars(D)], vars\[\] [vars_index(D)]")
	for(var/v in list(1, 2, 4, 8, 16, 32, 64, 128, 255, 256, 512, 32768, 65535, 65536, 70000, 16777216, -1, -5, 3.7, 0.5, 1e30))
		regress_log("[T] = [v]", set_flags(D, v))
	set_flags(D, 5)
	regress_log("[T] = null", set_flags(D, null))
	set_flags(D, 5)
	regress_log("[T] = text", set_flags(D, "3"))
	set_flags(D, 5)
	regress_log("[T] = list", set_flags(D, list(3)))
	set_flags(D, 5)
	regress_log("[T] = datum", set_flags(D, new /datum))
	regress_log("[T] = combination", set_flags(D, VIS_INHERIT_ICON | VIS_INHERIT_DIR | VIS_HIDE))
	try
		D.vars["vis_flags"] = 9
		regress_log("[T] vars\[\] = 9", get_flags(D))
	catch
		regress_log("[T] vars\[\] = 9", "runtime, [get_flags(D)]")
	try
		D:vis_flags |= 2
		D:vis_flags &= ~8
		regress_log("[T] |= and &=", get_flags(D))
	catch
		regress_log("[T] |= and &=", "runtime")

/proc/vars_of_types()
	var/mutable_appearance/MA = new
	regress_log("typed MA default", MA.vis_flags)
	MA.vis_flags = VIS_INHERIT_PLANE | VIS_INHERIT_ID
	regress_log("typed MA", MA.vis_flags)
	regress_log("initial MA", initial(MA.vis_flags))
	regress_log("nameof", nameof(/mutable_appearance::vis_flags))
	regress_log(":: ", /mutable_appearance/preset::vis_flags)
	var/mutable_appearance/preset/P = new
	regress_log("MA preset", "[P.vis_flags] initial [initial(P.vis_flags)]")
	P = new(null)
	regress_log("MA preset, null", P.vis_flags)
	P = new("x")
	regress_log("MA preset, text", P.vis_flags)
	P = new('t.dmi')
	regress_log("MA preset, icon", P.vis_flags)
	P = new(new /obj/other)
	regress_log("MA preset, obj", P.vis_flags)
	var/mutable_appearance/N = new /mutable_appearance{vis_flags = 6}()
	regress_log("MA modified type", N.vis_flags)
	var/obj/preset/O = new
	regress_log("obj preset", "[O.vis_flags] initial [initial(O.vis_flags)]")
	var/turf/preset/T = new(locate(3, 3, 1))
	regress_log("turf preset", "[T.vis_flags] initial [initial(T.vis_flags)]")

/proc/in_appearance()
	var/mutable_appearance/MA = new
	MA.vis_flags = 5
	var/obj/A = new
	A.vis_flags = 64
	A.appearance = MA
	regress_log("obj.appearance = MA", A.vis_flags)
	var/mob/M = new
	M.appearance = MA.appearance
	regress_log("mob.appearance = MA.appearance", M.vis_flags)
	var/turf/T = locate(4, 4, 1)
	T.appearance = MA
	regress_log("turf.appearance = MA", T.vis_flags)
	var/area/R = new
	R.appearance = MA
	regress_log("area.appearance = MA", "[get_flags(R)] appearance [get_flags(R.appearance)]")
	var/image/I = image(null)
	I.appearance = MA
	regress_log("image.appearance = MA", "[get_flags(I)] appearance [get_flags(I.appearance)]")
	var/obj/B = new
	B.appearance = I
	regress_log("obj.appearance = that image", B.vis_flags)
	B.vis_flags = 7
	B.appearance = I.appearance
	regress_log("obj.appearance = that image.appearance", B.vis_flags)
	B.vis_flags = 7
	B.appearance = image('t.dmi')
	regress_log("obj.appearance = plain image", B.vis_flags)
	B.vis_flags = 7
	B.appearance = null
	regress_log("obj.appearance = null", B.vis_flags)
	B.vis_flags = 7
	B.appearance = 't.dmi'
	regress_log("obj.appearance = icon", B.vis_flags)

	A = new
	A.vis_flags = 12
	regress_log("new MA(obj)", new /mutable_appearance(A):vis_flags)
	regress_log("new MA(obj.appearance)", new /mutable_appearance(A.appearance):vis_flags)
	regress_log("new MA(MA)", new /mutable_appearance(MA):vis_flags)
	regress_log("new MA(image of MA)", new /mutable_appearance(I):vis_flags)
	var/mutable_appearance/C = new
	C.vis_flags = 1
	C.appearance = A
	regress_log("MA.appearance = obj", C.vis_flags)
	C.appearance = image(null)
	regress_log("MA.appearance = plain image", C.vis_flags)
	var/image/J = image(A)
	regress_log("image(obj)", "[get_flags(J)] appearance [get_flags(J.appearance)] MA [new /mutable_appearance(J):vis_flags]")
	regress_log("obj.appearance's vis_flags", get_flags(A.appearance))
	regress_log("MA.appearance's vis_flags", get_flags(MA.appearance))
	regress_log("set on an appearance", set_flags(A.appearance, 3))
	var/obj/K = new
	K.vis_flags = 7
	K.icon_state = "x"
	regress_log("a later look change keeps it", K.vis_flags)

/proc/as_overlay()
	var/mutable_appearance/MA = new
	MA.icon_state = "a"
	MA.vis_flags = 5
	var/obj/A = new
	A.vis_flags = 64
	A.overlays += MA
	A.underlays += MA
	regress_log("overlay of MA", get_flags(A.overlays[1]))
	regress_log("underlay of MA", get_flags(A.underlays[1]))
	regress_log("owner after it", A.vis_flags)
	regress_log("new MA(overlay)", new /mutable_appearance(A.overlays[1]):vis_flags)
	var/obj/B = new
	B.appearance = A.overlays[1]
	regress_log("obj.appearance = overlay", B.vis_flags)
	regress_log("obj.appearance = overlay, type", A.overlays[1]:type)
	var/obj/O = new
	O.icon_state = "a"
	O.vis_flags = 6
	A.overlays.Cut()
	A.overlays += O
	regress_log("overlay of obj", "[get_flags(A.overlays[1])] MA [new /mutable_appearance(A.overlays[1]):vis_flags]")
	regress_log("set on an overlay", set_flags(A.overlays[1], 3))
	var/mutable_appearance/H = new
	H.overlays += MA
	regress_log("overlay in an MA", get_flags(H.overlays[1]))

/proc/compare()
	var/obj/A = new
	var/obj/B = new
	regress_log("same objs ==", A.appearance == B.appearance)
	var/before = "\ref[A.appearance]"
	B.vis_flags = 5
	regress_log("other vis_flags ==", A.appearance == B.appearance)
	A.vis_flags = 5
	regress_log("same vis_flags ==", A.appearance == B.appearance)
	regress_log("ref changed", before != "\ref[A.appearance]")
	A.vis_flags = 0
	regress_log("ref back", before == "\ref[A.appearance]")

	var/mutable_appearance/M1 = new
	M1.icon_state = "a"
	var/mutable_appearance/M2 = new
	M2.icon_state = "a"
	M2.vis_flags = 5
	var/obj/O = new
	O.overlays += M1
	O.overlays += M2
	regress_log("both added", O.overlays.len)
	regress_log("overlays ==", O.overlays[1] == O.overlays[2])
	O.overlays -= M2
	regress_log("second taken out", "[O.overlays.len] left [length(O.overlays) ? get_flags(O.overlays[1]) : "none"]")
	O.overlays = list(M1)
	O.overlays -= M2
	regress_log("other vis_flags taken out", O.overlays.len)
	O.overlays = list(M2)
	O.overlays -= M1
	regress_log("no vis_flags taken out", O.overlays.len)
	O.overlays = list(M1)
	regress_log("other vis_flags in overlays", (M2 in O.overlays) ? 1 : 0)
	O.overlays = list(M1)
	O.overlays |= M2
	regress_log("|= other vis_flags", O.overlays.len)
	var/obj/P1 = new /obj/other
	var/obj/P2 = new /obj/other
	P2.vis_flags = 5
	O.overlays = list(P1)
	O.overlays -= P2
	regress_log("obj, other vis_flags taken out", O.overlays.len)
	O.overlays = list(image('t.dmi', "a"))
	var/mutable_appearance/M3 = new(image('t.dmi', "a"))
	M3.vis_flags = 5
	O.overlays -= M3
	regress_log("image, MA with vis_flags taken out", O.overlays.len)

/proc/animated()
	var/obj/A = new(locate(5, 5, 1))
	A.vis_flags = 1
	try
		animate(A, vis_flags = 6, alpha = 100, time = 2)
		regress_log("animate vis_flags", "[A.vis_flags] alpha [A.alpha]")
	catch
		regress_log("animate vis_flags", "runtime, [A.vis_flags] alpha [A.alpha]")
	sleep(5)
	regress_log("after it", A.vis_flags)
	var/mutable_appearance/MA = new(A)
	MA.vis_flags = 24
	animate(A, appearance = MA, time = 2)
	regress_log("animate appearance", A.vis_flags)

// Setting it on an image isn't an error. This checks if it ends up in the appearance.
/proc/set_on_image()
	var/image/I = image('t.dmi')
	I:vis_flags = 5
	var/obj/A = new
	A.appearance = I
	regress_log("set on an image, then on an obj", A.vis_flags)
	regress_log("set on an image, then on an MA", new /mutable_appearance(I):vis_flags)
	I = image(A)
	A.vis_flags = 6
	I.appearance = A
	I:vis_flags = 0
	A.vis_flags = 3
	A.appearance = I
	regress_log("cleared on an image, then on an obj", A.vis_flags)

/proc/saved()
	var/mutable_appearance/MA = new
	MA.vis_flags = 5
	MA.icon_state = "a"
	var/obj/A = new
	A.vis_flags = 6
	fdel("vis.sav")
	var/savefile/S = new("vis.sav")
	S["ma"] << MA
	S["obj"] << A
	var/mutable_appearance/MB
	var/obj/B
	S["ma"] >> MB
	S["obj"] >> B
	regress_log("saved MA", MB ? "[MB.vis_flags] [MB.icon_state]" : "null")
	regress_log("saved obj", B ? "[B.vis_flags]" : "null")

/proc/try_vis(datum/thing, name)
	var/obj/A = new(locate(6, 6, 1))
	try
		A.vis_contents += thing
		regress_log("vis_contents += [name]", A.vis_contents.len)
	catch
		regress_log("vis_contents += [name]", "runtime, [A.vis_contents.len]")

/proc/in_vis_contents()
	var/mutable_appearance/MA = new
	MA.vis_flags = 5
	try_vis(image('t.dmi'), "image")
	try_vis(MA, "MA")
	try_vis(MA.appearance, "appearance")
	try_vis(new /area, "area")
	var/obj/O = new
	O.appearance = MA
	try_vis(O, "obj with the MA's look")
