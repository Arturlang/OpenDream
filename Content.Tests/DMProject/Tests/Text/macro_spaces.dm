// \proper and \improper take one space after them, not all. Values from BYOND 516.1686.
/obj/ms

/proc/RunTest()
	var/obj/ms/O = new
	O.name = "\improper   wide"
	ASSERT("[O]" == "The   wide")
	ASSERT("\the [O]" == "the   wide")
	O.name = "\proper  Bob"
	ASSERT("[O]" == " Bob")
	O.name = "\improper thing"
	ASSERT("[O]" == "The thing")
