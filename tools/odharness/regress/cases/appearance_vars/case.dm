// A.appearance = x has to copy density, gender, luminosity, suffix, text and screen_loc too

/image/typed
	icon_state = "typed"
	gender = "plural"
/mutable_appearance/typed
	icon_state = "typed"
	gender = "plural"
	layer = 7
/obj/src
	density = 1
	gender = "male"
	luminosity = 2
	screen_loc = "2,2"
	verb/v()
/obj/plain
	verb/v1()
	verb/v2()
/proc/show(D)
	. = "d[D:density] g=[D:gender] l=[D:luminosity] st=[D:icon_state] layer=[D:layer] plane=[D:plane] name=[D:name] text=[D:text] verbs=[length(D:verbs)] sl=[D:screen_loc]"
/proc/regress_run()
	for(var/v in list("null", "text", "obj", "MA", "num"))
		for(var/T in list(/image, /image/typed, /mutable_appearance, /mutable_appearance/typed, /obj/plain, /mob))
			var/D = new T
			D:name = "was"
			D:screen_loc = "4,4"
			switch(v)
				if("null") D:appearance = null
				if("text") D:appearance = "st"
				if("obj") D:appearance = new /obj/src
				if("MA") D:appearance = new /mutable_appearance(new /obj/src)
				if("num") D:appearance = 3
			regress_log("[T] = [v]", show(D))
	regress_log("typed MA(icon)", show(new /mutable_appearance/typed('t.dmi')))
	regress_log("typed image(icon)", show(new /image/typed('t.dmi')))
	regress_log("typed image(text)", show(new /image/typed("x")))
	regress_log("image(icon, null, x)", show(image('t.dmi', null, "x")))
	var/obj/plain/P = new
	animate(P, appearance = new /obj/src, time = 5)
	regress_log("animate", show(P))
	P = new
	animate(P, appearance = new /mutable_appearance(new /obj/src), time = 5)
	regress_log("animate MA", show(P))
	var/obj/src/S = new
	P.overlays += S
	P.overlays -= S
	regress_log("overlay removed", P.overlays.len)
	P.overlays += S
	S.density = 0
	P.overlays -= S
	regress_log("overlay, other density", P.overlays.len)
