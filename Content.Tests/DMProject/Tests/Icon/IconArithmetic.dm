// Icon arithmetic: + - * with a color text, an icon, or (only *) a number. Values recorded on BYOND 516.1686.

/proc/arith_pix(icon/I)
	return "[I.GetPixel(1,1)],[I.GetPixel(5,5)],[I.GetPixel(20,20)],[I.GetPixel(32,32)]"

/proc/arith_check(name, icon/I, expected)
	if(!istype(I))
		CRASH("[name]: not an icon: [I]")
	var/got = arith_pix(I)
	if(got != expected)
		CRASH("[name]: expected [expected], got [got]")

/proc/arith_bad(name, icon/I, operand)
	try
		var/r = I * operand
		CRASH("[name]: no error, got [r]")
	catch(var/exception/e)
		if(e.name != "bad icon operation")
			CRASH("[name]: wrong error [e.name]")

/proc/RunTest()
	var/icon/B = icon('hanoi.dmi', "gradient")
	var/icon/K = icon('hanoi.dmi', "gradient")
	K.Flip(EAST)

	// Goonstation fish_collection.dm: icon * "#000000" for a silhouette
	arith_check("*black", B * "#000000", "#000000,#000000e0,#0000004e,#00000017")
	arith_check("*color", B * "#ff800080", "#00000080,#00000070,#00000027,#0000000c")
	arith_check("+color", B + "#102030", "#1020ff,#1020ffe0,#1020ff4e,#1020ff17")
	arith_check("-color", B - "#102030", "#0000cf,#0000cfe0,#0000cf4e,#0000cf17")
	arith_check("*2", B * 2, "#0000ff,#0000ffe0,#0000ff4e,#0000ff17")
	arith_check("*0.5", B * 0.5, "#000080,#000080e0,#0000804e,#00008017")
	arith_check("*icon", B * K, "#0000ff17,#0000ff21,#0000ff28,#0000ff17")
	arith_check("-icon", B - K, "#00000017,#00000021,#00000028,#00000017")
	// The plain operators make a new icon
	arith_check("unchanged", B, "#0000ff,#0000ffe0,#0000ff4e,#0000ff17")
	ASSERT(B * "#000000" != B)

	// += -= *= change the icon itself
	var/icon/C = icon('hanoi.dmi', "gradient")
	var/icon/same = C
	C *= "#000000"
	ASSERT(C == same)
	arith_check("*=", C, "#000000,#000000e0,#0000004e,#00000017")
	C = icon('hanoi.dmi', "gradient")
	same = C
	C += "#102030"
	ASSERT(C == same)
	arith_check("+=", C, "#1020ff,#1020ffe0,#1020ff4e,#1020ff17")
	C -= "#102030"
	ASSERT(C == same)

	arith_bad("null", B, null)
	arith_bad("bad text", B, "foo")
	arith_bad("list", B, list(1, 2))
	try
		var/r = B + 2
		CRASH("+2: no error, got [r]")
	catch(var/exception/e)
		ASSERT(e.name == "bad icon operation")
