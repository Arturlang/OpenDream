// contents.Cut(), len and -= on objs, mobs and turfs

/proc/names(list/L)
	. = ""
	for(var/atom/A in L)
		. += "[A.name] "
/proc/fill(atom/B)
	B.contents = null
	for(var/n in list("a", "b", "c", "d", "e"))
		var/obj/O = new(B)
		O.name = n
/obj/Exited()
	regress_log("Exited", "called")
/proc/regress_run()
	for(var/atom/B in list(new /obj, locate(1,1,1)))
		regress_log("--", B.type)
		fill(B)
		try
			B.contents.Cut(2, 4)
		catch(var/exception/ex214)
			regress_log("Cut(2,4)", "threw")
		regress_log("n", names(B.contents))
		fill(B)
		try
			B.contents.Cut(3)
		catch(var/exception/ex217)
			regress_log("Cut(3)", "threw")
		regress_log("n", names(B.contents))
		fill(B)
		try
			B.contents.Cut(-2)
		catch(var/exception/ex220)
			regress_log("Cut(-2)", "threw")
		regress_log("n", names(B.contents))
		fill(B)
		try
			B.contents.Cut(2,-1)
		catch(var/exception/ex223)
			regress_log("Cut(2,-1)", "threw")
		regress_log("n", names(B.contents))
		fill(B)
		try
			B.contents.Cut(1,99)
		catch(var/exception/ex226)
			regress_log("Cut(1,99)", "threw")
		regress_log("n", names(B.contents))
		fill(B)
		try
			B.contents.Cut()
		catch(var/exception/ex229)
			regress_log("Cut()", "threw")
		regress_log("n", names(B.contents))
		fill(B)
		var/obj/K = B.contents[2]
		try
			B.contents -= K
		catch(var/exception/ex233)
			regress_log("-=", "threw")
		regress_log("n", names(B.contents))
		regress_log("K.loc", K.loc)
		try
			B.contents -= K
		catch(var/exception/ex236)
			regress_log("-= not in", "threw")
		try
			B.contents -= "x"
		catch(var/exception/ex237)
			regress_log("-= text", "threw")
		try
			B.contents -= null
		catch(var/exception/ex238)
			regress_log("-= null", "threw")
		try
			B.contents -= list(B.contents[1], K, "x")
		catch(var/exception/ex239)
			regress_log("-= list", "threw")
		regress_log("n", names(B.contents))
		try
			B.contents += list(K, new /obj)
		catch(var/exception/ex241)
			regress_log("+= list", "threw")
		regress_log("n", names(B.contents))
		try
			B.contents += null
		catch(var/exception/ex243)
			regress_log("+= null", "threw")
		try
			regress_log("r", B.contents.Remove(K))
		catch(var/exception/ex244)
			regress_log("Remove", "threw")
		regress_log("n", names(B.contents))
		try
			B.contents.len = 1
		catch(var/exception/ex246)
			regress_log("len", "threw")
		regress_log("n", names(B.contents))
		try
			B.contents.len = 3
		catch(var/exception/ex248)
			regress_log("len up", "threw")
		try
			B.contents[1] = K
		catch(var/exception/ex249)
			regress_log("set", "threw")
		regress_log("n", names(B.contents))
		try
			B.contents += B.contents[1]
		catch(var/exception/ex251)
			regress_log("again", "threw")
		try
			B.contents.Insert(1, new /mob)
		catch(var/exception/ex252)
			regress_log("Insert", "threw")
		regress_log("n", names(B.contents))
		try
			B.contents.Swap(1, 2)
		catch(var/exception/ex254)
			regress_log("Swap", "threw")
		try
			B.contents &= list(K)
		catch(var/exception/ex255)
			regress_log("&=", "threw")
		regress_log("n", names(B.contents))
		try
			B.contents |= list(K, new /mob)
		catch(var/exception/ex257)
			regress_log("|=", "threw")
		regress_log("n", names(B.contents))
		fill(B)
		var/obj/other = new
		other.contents += B.contents
		regress_log("moved", names(other.contents))
		regress_log("n", names(B.contents))
		other.contents += other.contents
		regress_log("own", names(other.contents))
		B.contents |= other.contents
		regress_log("back", names(B.contents))
