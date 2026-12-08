// Values from BYOND 516.1686 (passes there): color = list(...) forms and how color reads back
/proc/color_of(v)
	var/obj/O = new
	O.color = v
	var/c = O.color
	return islist(c) ? json_encode(c) : (isnull(c) ? "null" : c)

/proc/RunTest()
	// Three numbers: r/255, g/255, b/255 on the diagonal; a plain color reads back as text
	ASSERT(color_of(list(1, 2, 3)) == "#010203")
	ASSERT(color_of(list(255, 128, 0)) == "#ff8000")
	ASSERT(color_of(list(0.5, 127.5, 300)) == "\[0.00196078,0,0,0,0,0.5,0,0,0,0,1.17647,0,0,0,0,1,0,0,0,0]")
	// One color text: that color
	ASSERT(color_of(list("#f00")) == "#ff0000")
	ASSERT(color_of(list("#00ff00")) == "#00ff00")
	// Color rows r, g, b, a, constant; the alpha row of a color with no alpha part has 1
	ASSERT(color_of(list("#f00", "#0f0", "#00f", "#fff")) == "\[1,0,0,0,0,1,0,0,0,0,1,0,1,1,1,1,0,0,0,0]")
	ASSERT(color_of(list("#ff0000", "#00ff00", "#0000ff", "#102030", "#405060")) == "\[1,0,0,0,0,1,0,0,0,0,1,0,0.0627451,0.12549,0.188235,1,0.25098,0.313726,0.376471,0]")
	// 0.5 reads back as 80
	ASSERT(color_of(list(0.5,0,0, 0,1,0, 0,0,1)) == "#80ffff")
	// 10 and 11 numbers: the missing constants are 0. Other lengths are no color, not an error.
	ASSERT(color_of(list(0.5,0,0, 0,1,0, 0,0,1, 0.2)) == "\[0.5,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1,0.2,0,0,0]")
	ASSERT(color_of(list(0.5,0,0, 0,1,0, 0,0,1, 0.2, 0.3)) == "\[0.5,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1,0.2,0.3,0,0]")
	ASSERT(color_of(list(1,2,3,4,5,6,7,8,9,10,11,12,13)) == "null")
	ASSERT(color_of(list(5)) == "null")
