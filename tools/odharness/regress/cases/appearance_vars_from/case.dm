// Appearance vars that don't affect drawing (density, gender and so on), for everything that has an appearance

var/list/names = list("density", "opacity", "luminosity", "infra_luminosity", "gender", "suffix", "text", "screen_loc", "dir", "icon_state", "name", "layer", "plane")
/proc/show(D)
	. = ""
	for(var/n in names)
		var/v
		try
			v = D:vars[n]
		catch
			v = null
		. += "[n]=[v] "
/obj/src
	density = 1
	luminosity = 3
	infra_luminosity = 2
	gender = "male"
	suffix = "suf"
	text = "Q"
	screen_loc = "2,2"
	dir = 4
	icon_state = "st"
	opacity = 1
	verb/v1()
/obj/other
	density = 1
	gender = "female"
	luminosity = 1
	suffix = "mine"
	screen_loc = "3,3"
	verb/v2()
/turf/wall
	density = 1
	opacity = 1
/image/typed
	density = 1
	gender = "plural"

/proc/regress_run()
	var/exception/ex
	var/obj/src/S = new
	regress_log("defaults MA", show(new /mutable_appearance))
	regress_log("defaults image", show(new /image))
	regress_log("defaults typed image", show(new /image/typed))
	regress_log("defaults obj", show(new /obj))
	regress_log("defaults mob", show(new /mob))
	regress_log("MA(obj)", show(new /mutable_appearance(S)))
	regress_log("MA(appearance)", show(new /mutable_appearance(S.appearance)))
	regress_log("image(obj)", show(image(S)))
	regress_log("image(appearance)", show(image(S.appearance)))
	var/mutable_appearance/M = new(S)
	regress_log("image(MA)", show(image(M)))
	regress_log("MA(MA)", show(new /mutable_appearance(M)))
	regress_log("MA(image)", show(new /mutable_appearance(image(S))))
	regress_log("MA(path)", show(new /mutable_appearance(/obj/src)))
	regress_log("image(path)", show(image(/obj/src)))
	regress_log("MA(text)", show(new /mutable_appearance("zz")))
	var/list/vals = list("text"="zz", "path"=/obj/src, "null"=null, "icon"='t.dmi', "number"=5, "list"=list(1), "datum"=new /datum, "turf path"=/turf/wall, "image path"=/image)
	for(var/k in vals)
		var/obj/other/O = new
		try
			O.appearance = vals[k]
		catch(var/exception/ex65)
			regress_log(k, "threw")
		regress_log("obj = [k]", show(O))
		regress_log("verbs", O.verbs.len)
		var/mutable_appearance/A = new(new /obj/other)
		try
			A.appearance = vals[k]
		catch(var/exception/ex69)
			regress_log(k, "threw")
		regress_log("MA = [k]", show(A))
	var/turf/wall/W = new(locate(2,2,1))
	var/mutable_appearance/N = new(W)
	N.icon_state = "x"
	W.appearance = N
	regress_log("wall = own MA", show(W))
	W.appearance = new /mutable_appearance
	regress_log("wall = new MA", show(W))
	S.overlays += new /obj/other
	S.overlays += M
	regress_log("overlay density", S.overlays[1]:density)
	regress_log("overlay gender", S.overlays[1]:gender)
	regress_log("overlay suffix", S.overlays[1]:suffix)
	regress_log("overlay luminosity", S.overlays[1]:luminosity)
	regress_log("MA(overlay)", show(new /mutable_appearance(S.overlays[1])))
	regress_log("MA(overlay MA)", show(new /mutable_appearance(S.overlays[2])))
	var/obj/T = new
	T.appearance = S.overlays[1]
	regress_log("obj = overlay", show(T))
	var/X = S.appearance
	try
		regress_log("app density", X:density)
	catch(var/exception/ex92)
		regress_log("app", "threw")
	try
		regress_log("app gender", X:gender)
	catch(var/exception/ex93)
		regress_log("app", "threw")
	try
		regress_log("app suffix", X:suffix)
	catch(var/exception/ex94)
		regress_log("app", "threw")
	try
		regress_log("app text", X:text)
	catch(var/exception/ex95)
		regress_log("app", "threw")
	try
		regress_log("app luminosity", X:luminosity)
	catch(var/exception/ex96)
		regress_log("app", "threw")
	try
		regress_log("app infra", X:infra_luminosity)
	catch(var/exception/ex97)
		regress_log("app", "threw")
	try
		regress_log("app screen_loc", X:screen_loc)
	catch(var/exception/ex98)
		regress_log("app", "threw")
	try
		regress_log("app opacity", X:opacity)
	catch(var/exception/ex99)
		regress_log("app", "threw")
	for(var/n in names)
		var/obj/P = new
		var/obj/Q = new
		var/same = P.appearance == Q.appearance
		P.vars[n] = S.vars[n]
		regress_log("same [n]", "[same] [P.appearance == Q.appearance]")
