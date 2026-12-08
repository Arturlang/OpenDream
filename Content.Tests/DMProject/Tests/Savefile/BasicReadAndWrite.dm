/datum/foobar

/proc/RunTest()
	var/savefile/S = new("savefile.sav")
	var/savefile/S2 = null
	var/V

	// Indexing the object to write/read the savefile
	S["ABC"] = 5
	ASSERT(V == null)
	ASSERT(S["ABC"] == 5)
	V = S["ABC"]
	ASSERT(V == 5)

	// << and >> can do the same thing
	S["DEF"] << 10
	S["DEF"] >> V
	ASSERT(S["DEF"] == 10)
	ASSERT(V == 10)
	S["notakey"] >> V
	ASSERT(V == null)
	
	// test path
	S["pathymcpathface"] << /datum/foobar
	ASSERT(S["pathymcpathface"] == /datum/foobar)
	
	// test list()
	var/list/array = list("3.14159", "pizza")
	S["pie"] << array
	ASSERT(S["pie"] ~= array)
	var/list/assoc = list("6.28" = "pizza", "aaaaa" = "bbbbbbb")
	S["pie2"] << assoc
	ASSERT(S["pie2"] ~= assoc)

	// Shouldn't evaluate CRASH
	//NB: using = rather than << here because << *does* evaluate the RHS regardless of the nullness of the LHS
	S2?["ABC"] = CRASH("rhs should not evaluate due to null-conditional")

	// Test EOF
	S.cd = "DEF"
	var/out
	ASSERT(S.eof == 0)
	S >> out
	ASSERT(out == 10)
	ASSERT(S.eof == 1)
	S.eof = -1
	S.cd = "/"
	ASSERT(S["DEF"] == null)

	//Test dir
	S.cd = "/"
	var/dir = S.dir
	var/dir_compare = list("ABC", "DEF", "notakey", "pathymcpathface", "pie", "pie2") 
	ASSERT(length(dir) == length(dir_compare))
	for(var/d in dir)
		ASSERT(d in dir_compare)

	//test add
	dir += "test/beep"
	dir_compare = list("ABC", "DEF", "notakey", "pathymcpathface", "pie", "pie2", "test")
	ASSERT(length(dir) == length(dir_compare))
	for(var/d in dir)
		ASSERT(d in dir_compare)
	ASSERT(S["test"] == null)
	S.cd = "test"
	ASSERT(S.eof == 1)
	ASSERT(dir ~= list("beep"))

	//test del
	S.cd = "/"
	dir -= "test"
	dir_compare = list("ABC", "DEF", "notakey", "pathymcpathface", "pie", "pie2")
	ASSERT(length(dir) == length(dir_compare))
	for(var/d in dir)
		ASSERT(d in dir_compare)

	//test rename and null
	dir[1] = "CBA"
	dir_compare = list("CBA", "DEF", "notakey", "pathymcpathface", "pie", "pie2")
	ASSERT(length(dir) == length(dir_compare))
	for(var/d in dir)
		ASSERT(d in dir_compare)

	ASSERT(S["CBA"] == 5)

	S["outer/inner/value"] << 123
	S.cd = "outer"
	ASSERT(S.eof == 1)
	S.cd = "inner"
	ASSERT(S.eof == 1)
	S.cd = "value"
	ASSERT(S.eof == 0)

	fdel("savefile.sav")

	// A file that is not a savefile opens as an empty, read-only savefile (as BYOND 516)
	fdel("badsavefile.sav")
	file("badsavefile.sav") << "hey wait, this isn't json! oh well, better fail miserably and die"
	var/bad_size = length(file("badsavefile.sav"))
	var/savefile/bad = new("badsavefile.sav")
	ASSERT(bad != null)
	ASSERT(length(bad.dir) == 0)
	var/error = null
	try
		bad["x"] << 1
	catch(var/exception/e)
		error = "[e]"
	ASSERT(error == "savefile is read-only")
	error = null
	try
		bad.dir += "y"
	catch(var/exception/e2)
		error = "[e2]"
	ASSERT(error == "savefile is read-only")
	var/v
	bad["z"] >> v
	ASSERT(v == null)
	del bad
	ASSERT(length(file("badsavefile.sav")) == bad_size)
	fdel("badsavefile.sav")
