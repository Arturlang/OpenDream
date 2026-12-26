// animate() with a whole appearance or a list of vars, either named or unnamed next to a named argument
#define L(N, V) regress_log(N, V)
/world/Error(exception/e)
	L("error", "[e.name]")
/obj/a
	icon_state = "a"
	verb/av()
		set hidden = 1
/proc/st(atom/T)
	return "is [T.icon_state] dir [T.dir] col [T.color] a [T.alpha] lay [T.layer] pl [T.plane] px [T.pixel_x] py [T.pixel_y] tr [T.transform.a],[T.transform.c] nm [T.name] ds [T.desc] inv [T.invisibility] op [T.opacity] mo [T.mouse_opacity] mt [T.maptext] ov [T.overlays.len] un [T.underlays.len] fi [T.filters.len] vb [T.verbs.len] ic [T.icon] bl [T.blend_mode] rt [T.render_target]"
/proc/look()
	var/mutable_appearance/M = new
	M.icon_state = "m"
	M.dir = 4
	M.color = "#ff0000"
	M.alpha = 100
	M.layer = 7
	M.plane = 3
	M.pixel_x = 5
	M.pixel_y = 6
	M.transform = matrix(2, 0, 1, 0, 2, 0)
	M.name = "new"
	M.desc = "dd"
	M.invisibility = 10
	M.luminosity = 3
	M.opacity = 1
	M.mouse_opacity = 2
	M.maptext = "mt"
	M.suffix = "sf"
	M.render_target = "rt"
	M.overlays += "o"
	M.underlays += "u"
	M.filters += filter(type = "blur", size = 1)
	M.glide_size = 4
	M.blend_mode = 2
	M.appearance_flags = 1
	M.gender = "female"
	return M
/proc/mk()
	var/obj/a/A = new(locate(2, 2, 1))
	A.name = "old"
	A.density = 1
	A.screen_loc = "1,1"
	return A
/proc/test(nm, obj/A)
	L(nm, st(A))
/proc/regress_run()
	lists_run()
	names_run()
	var/mutable_appearance/M = look()
	var/obj/A = mk()
	L("start", st(A))
	animate(A, appearance = M)
	L("no time", st(A))
	A = mk()
	animate(A, appearance = M, time = 0)
	L("time 0", st(A))
	A = mk()
	animate(A, appearance = M, time = 10)
	L("time 10", st(A))
	sleep(2)
	L("time 10 later", st(A))
	A = mk()
	animate(A, alpha = 50, appearance = M, time = 10)
	L("alpha before", st(A))
	A = mk()
	animate(A, appearance = M, alpha = 50, time = 10)
	L("alpha after", st(A))
	A = mk()
	animate(A, pixel_x = 40, time = 5)
	animate(appearance = M, time = 5)
	animate(pixel_x = 9, icon_state = "z", time = 5)
	L("chain", st(A))
	A = mk()
	animate(A, pixel_y = 40, time = 5)
	animate(A, appearance = M, time = 5, flags = ANIMATION_PARALLEL)
	L("parallel", st(A))
	A = mk()
	A.pixel_x = 10
	A.alpha = 200
	A.color = "#00ff00"
	animate(A, appearance = M, time = 5, flags = ANIMATION_RELATIVE)
	L("relative", st(A))
	A = mk()
	animate(A, appearance = M, time = 5, flags = ANIMATION_END_NOW)
	L("end now", st(A))
	A = mk()
	animate(A, appearance = M, time = 5, tag = "t")
	L("tag", st(A))
	A = mk()
	animate(A, appearance = M, time = 5, loop = -1)
	L("loop", st(A))
	var/obj/B = new
	B.color = "#0000ff"
	B.name = "bb"
	A = mk()
	animate(A, appearance = B, time = 5)
	L("obj", st(A))
	A = mk()
	animate(A, appearance = B.appearance, time = 5)
	L("obj.appearance", st(A))
	var/image/I = image('x.dmi', null, "im")
	I.pixel_x = 4
	A = mk()
	animate(A, appearance = I, time = 5)
	L("image", st(A))
	var/n = 0
	for(var/bad in list(null, 5, /obj/a, /mutable_appearance, list("alpha" = 30, "pixel_x" = 3), list(1, 2), matrix(), locate(2, 2, 1), 'x.dmi'))
		n++
		A = mk()
		try
			animate(A, appearance = bad, time = 5)
			L("bad [n]", st(A))
		catch(var/exception/e)
			L("bad [n] error", "[e.name] [st(A)]")
	var/turf/T = locate(3, 3, 1)
	animate(T, appearance = M, time = 5)
	L("turf", st(T))
	var/image/J = image('x.dmi', A, "im")
	animate(J, appearance = M, time = 5)
	L("img", "[J.icon_state] [J.alpha] [J.pixel_x] [J.loc == A] [J.overlays.len] [J.name]")
	A = mk()
	A.filters += filter(type = "blur", size = 1)
	try
		animate(A.filters[1], appearance = list(size = 5), time = 5)
		var/f = A.filters[1]
		L("filter", "[f:size]")
	catch(var/exception/e3)
		L("filter error", "[e3.name]")
	A = mk()
	try
		animate(A, appearance = list(alpha = 30), 5, 2)
		L("list", st(A))
	catch(var/exception/e4)
		L("list error", "[e4.name]")

/proc/lists_run()
	var/mutable_appearance/M = look()
	var/obj/B = new
	B.color = "#0000ff"
	var/list/li = list(alpha = 30, pixel_x = 4)
	var/obj/A
	A = mk()
	try
		animate(A, M, time = 5)
		L("ma t", st(A))
	catch(var/exception/e0)
		L("ma t error", "[e0.name] [st(A)]")
	A = mk()
	try
		animate(A, B.appearance, time = 5)
		L("app t", st(A))
	catch(var/exception/e1)
		L("app t error", "[e1.name] [st(A)]")
	A = mk()
	try
		animate(A, B, time = 5)
		L("obj t", st(A))
	catch(var/exception/e2)
		L("obj t error", "[e2.name] [st(A)]")
	A = mk()
	try
		animate(A, li, time = 5)
		L("list t", st(A))
	catch(var/exception/e3)
		L("list t error", "[e3.name] [st(A)]")
	A = mk()
	try
		animate(A, li, 5)
		L("list pos", st(A))
	catch(var/exception/e4)
		L("list pos error", "[e4.name] [st(A)]")
	A = mk()
	try
		animate(A, M, 5)
		L("ma pos", st(A))
	catch(var/exception/e5)
		L("ma pos error", "[e5.name] [st(A)]")
	A = mk()
	try
		animate(A, M, 5, loop = 2)
		L("ma pos3", st(A))
	catch(var/exception/e6)
		L("ma pos3 error", "[e6.name] [st(A)]")
	A = mk()
	try
		animate(A, M)
		L("ma only", st(A))
	catch(var/exception/e7)
		L("ma only error", "[e7.name] [st(A)]")
	A = mk()
	try
		animate(A, li)
		L("list only", st(A))
	catch(var/exception/e8)
		L("list only error", "[e8.name] [st(A)]")
	A = mk()
	try
		animate(A, 5, 2, appearance = M)
		L("num ma", st(A))
	catch(var/exception/e9)
		L("num ma error", "[e9.name] [st(A)]")
	A = mk()
	try
		animate(A, pixel_y = 3, time = 5)
		animate(li, time = 5)
		L("chain list", st(A))
	catch(var/exception/e10)
		L("chain list error", "[e10.name] [st(A)]")
	A = mk()
	try
		animate(A, pixel_y = 3, time = 5)
		animate(M, time = 5)
		L("chain ma", st(A))
	catch(var/exception/e11)
		L("chain ma error", "[e11.name] [st(A)]")
	A = mk()
	try
		animate(A, pixel_y = 3, time = 5)
		animate(appearance = li, time = 5)
		L("chain app", st(A))
	catch(var/exception/e12)
		L("chain app error", "[e12.name] [st(A)]")
	A = mk()
	try
		animate(A, time = 5, appearance = li, alpha = 70)
		L("list alpha", st(A))
	catch(var/exception/e13)
		L("list alpha error", "[e13.name] [st(A)]")
	A = mk()
	try
		animate(A, alpha = 70, appearance = li, time = 5)
		L("alpha list", st(A))
	catch(var/exception/e14)
		L("alpha list error", "[e14.name] [st(A)]")
	A = mk()
	try
		A.pixel_x = 10
		animate(A, appearance = li, time = 5, flags = ANIMATION_RELATIVE)
		L("list rel", st(A))
	catch(var/exception/e15)
		L("list rel error", "[e15.name] [st(A)]")
	A = mk()
	try
		animate(A, appearance = list(name = "nn"), time = 5)
		L("name list", st(A))
	catch(var/exception/e16)
		L("name list error", "[e16.name] [st(A)]")
	A = mk()
	try
		animate(A, appearance = list(bogus = 5, alpha = 9), time = 5)
		L("bogus list", st(A))
	catch(var/exception/e17)
		L("bogus list error", "[e17.name] [st(A)]")
	A = mk()
	try
		animate(A, appearance = list(alpha = 9, time = 5))
		L("time list", st(A))
	catch(var/exception/e18)
		L("time list error", "[e18.name] [st(A)]")
	A = mk()
	try
		animate(A, appearance = list(), time = 5)
		L("list empty", st(A))
	catch(var/exception/e19)
		L("list empty error", "[e19.name] [st(A)]")
	A = mk()
	try
		animate(A, "text", time = 5)
		L("text t", st(A))
	catch(var/exception/e20)
		L("text t error", "[e20.name] [st(A)]")
	A = mk()
	try
		animate(A, null, time = 5)
		L("null t", st(A))
	catch(var/exception/e21)
		L("null t error", "[e21.name] [st(A)]")
	A = mk()
	try
		animate(A, /obj/a, time = 5)
		L("type t", st(A))
	catch(var/exception/e22)
		L("type t error", "[e22.name] [st(A)]")
	A = mk()
	try
		animate(A, appearance = list(icon_state = "q", dir = 8, transform = matrix(3, 0, 0, 0, 3, 0)), time = 5)
		L("list state", st(A))
	catch(var/exception/e23)
		L("list state error", "[e23.name] [st(A)]")

/proc/names_run()
	var/obj/A = new(locate(2, 2, 1))
	for(var/n in list("name", "desc", "suffix", "gender", "density", "opacity", "icon", "icon_state", "dir", "color", "alpha", "layer", "plane", "pixel_x", "pixel_y", "pixel_z", "pixel_w", "icon_z", "icon_w", "transform", "invisibility", "luminosity", "infra_luminosity", "maptext", "maptext_x", "maptext_width", "glide_size", "blend_mode", "appearance_flags", "mouse_opacity", "render_source", "render_target", "overlays", "underlays", "filters", "vis_contents", "vis_flags", "screen_loc", "mouse_over_pointer", "mouse_drag_pointer", "mouse_drop_pointer", "mouse_drop_zone", "override", "verbs", "space", "appearance", "loop", "easing", "flags", "delay", "tag", "command", "bound_x", "text", "animate_movement", "loc", "x", "vars", "type"))
		var/list/li = list()
		li[n] = null
		try
			animate(A, appearance = li, time = 5)
			regress_log(n, "ok")
		catch(var/exception/e)
			regress_log(n, "[e.name]")
