// BYOND ignores the look, density and gender declared by a /mutable_appearance subtype. Only its New() can set them.

/mutable_appearance/sub
	icon = 't.dmi'
	icon_state = "typed"
	name = "subname"
	gender = "plural"
	layer = 7
	plane = 3
	alpha = 100
	color = "#ff0000"
	dir = 4
	density = 1
	appearance_flags = 8
	var/own = 5
	New()
		..()
		regress_log("New", "[own] [icon_state] [layer]")
/mutable_appearance/sub/nosuper
	own = 6
	New()
		regress_log("New nosuper", "[own] [icon_state] [layer]")
/mutable_appearance/sub/nonew
/mutable_appearance/plain
	icon_state = "typed"
	layer = 7
	var/own = 5
/image/sub
	icon_state = "typed"
	layer = 7
	plane = 3
	alpha = 100
	var/own = 5
/proc/show(D)
	. = "i=[D:icon] st=[D:icon_state] n=[D:name] g=[D:gender] l=[D:layer] p=[D:plane] a=[D:alpha] c=[D:color] d=[D:dir] dens=[D:density] f=[D:appearance_flags] own=[D:own]"
/obj/src
	icon_state = "src"
/proc/regress_run()
	for(var/T in list(/mutable_appearance/sub, /mutable_appearance/sub/nosuper, /mutable_appearance/sub/nonew, /mutable_appearance/plain, /image/sub))
		regress_log("[T]()", show(new T))
		regress_log("[T](null)", show(new T(null)))
		regress_log("[T](text)", show(new T("x")))
		regress_log("[T](icon)", show(new T('t.dmi')))
		regress_log("[T](obj)", show(new T(new /obj/src)))
		if(T != /image/sub)
			regress_log("[T](5)", show(new T(5)))
	var/mutable_appearance/plain/M = new()
	var/mutable_appearance/plain/C = new(M)
	regress_log("copy", show(C))
	regress_log("vars", initial(M.icon_state))
	regress_log("mod", show(new /mutable_appearance/plain{layer = 4; plane = 2; gender = "male"}))
