// Setting color sets alpha only when the color has an alpha part. Values from BYOND 516.1686.
/proc/RunTest()
	var/obj/O = new
	O.alpha = 10
	O.color = "#ff0000"
	ASSERT(O.alpha == 10)
	ASSERT(O.color == "#ff0000")
	O.color = null
	ASSERT(O.alpha == 10)
	O.color = "#gg0000"
	ASSERT(O.alpha == 10)
	O.color = "#ff000080"
	ASSERT(O.alpha == 128)
	O.alpha = 10
	O.color = "#5af8"
	ASSERT(O.alpha == 136)
	O.color = "transparent"
	ASSERT(O.alpha == 0)
	var/image/I = new
	I.alpha = 10
	I.color = "red"
	ASSERT(I.alpha == 10)
