// Goonstation keeps, for each overlay key, the index of the overlay in src.overlays (UpdateOverlays.dm). It compares
// ref(src.overlays[index]) with ref(image.appearance), cuts by index and trusts length(src.overlays). OD gave
// "Overlays on the fluid were modified by non-UpdateOverlays method" (fluid_core.dm display_overlay).
// This records how the overlays list behaves on BYOND.
/obj/thing
	icon = 'icon.dmi'
	icon_state = "a"

/proc/regress_run()
	var/obj/thing/A = new(locate(1, 1, 1))
	var/image/I = image('icon.dmi', "a")
	A.overlays += I
	regress_log("ref_eq", ref(A.overlays[1]) == ref(I.appearance))
	regress_log("ref_stable", ref(A.overlays[1]) == ref(A.overlays[1]))
	A.overlays += I
	regress_log("dup_len", length(A.overlays))
	var/image/I2 = image('icon.dmi', "a")
	I2.pixel_x = 5
	A.overlays += I2
	regress_log("len3", length(A.overlays))
	A.overlays.Cut(1, 2)
	regress_log("cut_len", length(A.overlays))
	regress_log("cut_order", "[A.overlays[1]:pixel_x],[A.overlays[2]:pixel_x]")
	A.overlays.len = 0
	regress_log("len0", length(A.overlays))
	A.overlays += null
	regress_log("add_null", length(A.overlays))
	A.overlays += ""
	regress_log("add_empty", length(A.overlays))
	A.overlays += 0
	regress_log("add_zero", length(A.overlays))
	A.overlays.len = 0

	var/image/L1 = image('icon.dmi', "a", layer = 5)
	var/image/L2 = image('icon.dmi', "a", layer = 3)
	A.overlays += L1
	A.overlays += L2
	regress_log("layer_order", "[A.overlays[1]:layer],[A.overlays[2]:layer]")
	A.overlays.len = 0

	var/image/D = image('icon.dmi', "a")
	D.dir = EAST
	A.overlays += D
	regress_log("dir_ref_eq", ref(A.overlays[1]) == ref(D.appearance))
	regress_log("dir_vals", "[D.dir],[A.overlays[1]:dir]")
	var/image/F = image('icon.dmi', "a", layer = FLOAT_LAYER)
	A.overlays += F
	regress_log("float_ref_eq", ref(A.overlays[2]) == ref(F.appearance))
	var/image/P = image('icon.dmi', "a")
	P.plane = 3
	A.overlays += P
	regress_log("plane_ref_eq", ref(A.overlays[3]) == ref(P.appearance))
	A.overlays.len = 0

	// fluid_core.dm display_overlay: one image per key, its icon_state and layer changed, then added again
	var/image/W = image('icon.dmi', "a")
	W.layer = 4
	A.overlays += W
	var/h = ref(W.appearance)
	regress_log("w_ref_eq", ref(A.overlays[1]) == h)
	W.icon_state = "b"
	regress_log("w_after_change", "[ref(A.overlays[1]) == h],[ref(W.appearance) == h]")
	A.overlays += W
	A.overlays.Cut(1, 2)
	regress_log("w_recut", "[length(A.overlays)],[ref(A.overlays[1]) == ref(W.appearance)]")

	var/mutable_appearance/MA = new(A)
	regress_log("ma_copy_len", length(MA.overlays))
	MA.overlays = null
	regress_log("ma_null_len", length(MA.overlays))
	A.appearance = MA
	regress_log("appearance_clear", length(A.overlays))

	// fluid_groups.dm: fluid_ma.overlays = F.overlays, then F.appearance = fluid_ma (one shared MA)
	var/obj/thing/B = new(locate(2, 1, 1))
	B.overlays += I
	B.overlays += I2
	B.overlays += I
	B.overlays += W
	var/mutable_appearance/SMA = new(B)
	SMA.overlays = null
	SMA.icon_state = "b"
	SMA.overlays = B.overlays
	regress_log("ma_assign_len", length(SMA.overlays))
	B.appearance = SMA
	regress_log("atom_after_ma_len", length(B.overlays))
	regress_log("atom_after_ma_ref", "[ref(B.overlays[1]) == ref(I.appearance)],[ref(B.overlays[2]) == ref(I2.appearance)],[ref(B.overlays[4]) == ref(W.appearance)]")
	var/obj/thing/C = new(locate(3, 1, 1))
	C.appearance = SMA
	regress_log("other_atom_ma_len", length(C.overlays))
	SMA.overlays = null
	C.appearance = SMA
	regress_log("other_atom_ma_null_len", length(C.overlays))
	SMA.underlays = list(I, I2)
	SMA.underlays = null
	regress_log("ma_underlays_null_len", length(SMA.underlays))
	SMA.overlays = list(I, I2)
	SMA.overlays = 5
	regress_log("ma_overlays_num_len", length(SMA.overlays))
	SMA.overlays = list(I, I2)
	SMA.overlays = "b"
	regress_log("ma_overlays_text_len", length(SMA.overlays))

	// overlays.len = 0 through a proc, as ClearAllOverlays does
	A.overlays += I
	A.overlays += I2
	A.overlays.len = 0
	A.overlays += I
	regress_log("len0_then_add", length(A.overlays))
	A.overlays.Cut()
	regress_log("cut_all", length(A.overlays))
