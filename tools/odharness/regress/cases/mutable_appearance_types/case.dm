// new() of a /mutable_appearance type ignores the look set by the type. Only vars set in the new{} itself are used.

/mutable_appearance/preset
	vis_flags = 6
	icon_state = "p"
	layer = 7
	plane = 3
	alpha = 100
	pixel_x = 4
	name = "nn"
	appearance_flags = 3
/mutable_appearance/preset/sub
	layer = 8
/mutable_appearance/with_new
	vis_flags = 6
	layer = 7
	New()
		regress_log("before ..()", "v=[vis_flags] l=[layer]")
		..()
		regress_log("after ..()", "v=[vis_flags] l=[layer]")
/mutable_appearance/no_parent_call
	vis_flags = 6
	layer = 7
	New()
		return

/proc/show(n, mutable_appearance/M)
	regress_log(n, "v=[M.vis_flags] st=[M.icon_state] l=[M.layer] p=[M.plane] a=[M.alpha] x=[M.pixel_x] n=[M.name] af=[M.appearance_flags]")

/proc/regress_run()
	show("type", new /mutable_appearance/preset)
	show("type, null", new /mutable_appearance/preset(null))
	show("type, text", new /mutable_appearance/preset("x"))
	show("type, icon", new /mutable_appearance/preset('t.dmi'))
	show("type, appearance", new /mutable_appearance/preset(new /mutable_appearance))
	show("subtype", new /mutable_appearance/preset/sub)
	show("type{}", new /mutable_appearance/preset{alpha = 50}())
	show("base{}", new /mutable_appearance{vis_flags = 6; layer = 9; alpha = 50}())
	show("base{}, text", new /mutable_appearance{vis_flags = 6; layer = 9}("x"))
	show("with New()", new /mutable_appearance/with_new)
	show("New() with no parent call", new /mutable_appearance/no_parent_call)
	var/obj/O = new
	O.overlays += /mutable_appearance/preset
	show("type path as overlay", new /mutable_appearance(O.overlays[1]))
	var/mutable_appearance/preset/P = new
	regress_log("initial", "[initial(P.vis_flags)] [initial(P.layer)] [initial(P.icon_state)]")
