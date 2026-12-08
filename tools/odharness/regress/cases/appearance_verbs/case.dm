// T80: "x.appearance = y" on an atom keeps its verbs when y is an atom or an appearance value, but takes the verbs
// of y when y is a /mutable_appearance object (BYOND 516; a mob loses its type verbs too). OD always kept them.
// The dir follows the same rule (DM test Image/appearance_assign_dir); here the dir of a mob and a turf too.
/obj/a
/obj/a/verb/va()
	set src in world

/obj/b
/obj/b/verb/vb()
	set src in world
/obj/b/verb/vb2()
	set src in world

/mob/m
/mob/m/verb/vm()

/proc/vx()
	set src in world

/proc/verb_names(atom/A)
	var/list/names = list()
	for(var/v in A.verbs)
		names += "[v]"
	return jointext(sortList(names), ",")

/proc/sortList(list/L)
	var/list/out = L.Copy()
	for(var/i in 1 to out.len)
		for(var/j in i + 1 to out.len)
			if(sorttext(out[j], out[i]) == 1)
				out.Swap(i, j)
	return out

/proc/regress_run()
	var/turf/T = locate(2, 2, 1)
	var/obj/b/B = new(T)
	B.verbs += /proc/vx
	var/obj/a/A1 = new(T)
	A1.appearance = B
	regress_log("atom_from_atom", verb_names(A1))
	var/obj/a/A2 = new(T)
	A2.appearance = B.appearance
	regress_log("atom_from_appearance", verb_names(A2))
	var/mutable_appearance/M = new(B)
	regress_log("ma_new_from_atom", verb_names(M))
	var/obj/a/A3 = new(T)
	A3.appearance = M
	regress_log("atom_from_ma", verb_names(A3))
	var/obj/a/A4 = new(T)
	A4.appearance = new /mutable_appearance
	regress_log("atom_from_fresh_ma", verb_names(A4))
	var/mob/m/MB = new(T)
	regress_log("mob_before", verb_names(MB))
	MB.dir = NORTH
	var/mutable_appearance/ME = new
	ME.dir = EAST
	MB.appearance = ME
	regress_log("mob_from_ma", "[verb_names(MB)] dir [MB.dir]")
	var/turf/T2 = locate(3, 3, 1)
	T2.dir = NORTH
	T2.appearance = ME
	regress_log("turf_from_ma_dir", T2.dir)
	T2.dir = NORTH
	T2.appearance = B
	regress_log("turf_from_atom_dir", T2.dir)
	var/image/I = image(null)
	I.appearance = M
	regress_log("image_from_ma", verb_names(I))
