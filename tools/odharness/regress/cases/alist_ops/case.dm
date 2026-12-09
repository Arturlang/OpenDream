// TG-27: /tg/ camera chunks do "current_camera.can_see() & turfs" (code/modules/mob/living/silicon/ai/freelook/
// chunk.dm:196), where can_see() gives an alist. OD's & took the alist as a number: "Value /alist was not the
// expected type of float". The list operators with alist and list operands on both sides.
/proc/sorted(list/l)
	var/list/out = l.Copy()
	for(var/i in 2 to length(out))
		for(var/j = i, j > 1 && sorttext(out[j - 1], out[j]) < 0, j--)
			out.Swap(j - 1, j)
	return out

/proc/show(v)
	if(istype(v, /alist))
		var/list/parts = list()
		for(var/k in v)
			parts += "[k]=[v[k]]"
		return "alist([jointext(sorted(parts), ",")])"
	if(istype(v, /list))
		var/list/parts = list()
		for(var/k in v)
			var/a = istext(k) ? v[k] : null
			parts += isnull(a) ? "[k]" : "[k]=[a]"
		return "list([jointext(parts, ",")])"
	return "[v]"

/proc/mklist()
	return list("a", "b" = 1, "c")

/proc/mkalist()
	return alist("b" = 2, "c" = 3, "d" = 4)

/proc/op(name, a, b)
	var/r
	try
		switch(name)
			if("&") r = a & b
			if("|") r = a | b
			if("^") r = a ^ b
			if("+") r = a + b
			if("-") r = a - b
			if("&=")
				a &= b
				r = a
			if("|=")
				a |= b
				r = a
			if("^=")
				a ^= b
				r = a
			if("+=")
				a += b
				r = a
			if("-=")
				a -= b
				r = a
	catch
		return "runtime"
	return show(r)

/proc/regress_run()
	for(var/o in list("&", "|", "^", "+", "-", "&=", "|=", "^=", "+=", "-="))
		regress_log("alist [o] list", op(o, mkalist(), mklist()))
		regress_log("list [o] alist", op(o, mklist(), mkalist()))
		regress_log("alist [o] alist", op(o, mkalist(), alist("c" = 9, "e" = 5)))
		regress_log("alist [o] key", op(o, mkalist(), "c"))
		regress_log("alist [o] other", op(o, mkalist(), "z"))
		regress_log("list [o] list", op(o, mklist(), list("c", "b" = 7, "e" = 5)))
	for(var/o in list("&", "|", "^", "+", "-"))
		regress_log("list [o] key", op(o, mklist(), "c"))
		regress_log("list [o] other", op(o, mklist(), "z"))
		regress_log("list [o] null", op(o, mklist(), null))
		regress_log("dups [o] list", op(o, list("a", "a", "b"), list("b", "e")))
	// The tg line: a fresh alist of turf-like keys with null values & a list
	var/alist/see = alist()
	see += "t1"
	see += "t2"
	see += "t3"
	regress_log("cansee & turfs", show(see & list("t2", "t3", "t4")))
