// text[i] counts UTF-8 bytes, as length() and copytext() do. Values from BYOND 516.1686.
// A byte inside a character gives U+FFFD; out of range is a runtime.
/proc/index_or_err(s, i)
	try
		return s[i]
	catch(var/exception/e)
		return "ERR [e.name]"

/proc/RunTest()
	var/s = "aфb" // 1 + 2 + 1 bytes
	ASSERT(length(s) == 4)
	ASSERT(s[1] == "a")
	ASSERT(s[2] == "ф")
	ASSERT(s[3] == "�")
	ASSERT(s[4] == "b")
	ASSERT(s[length(s)] == "b")
	ASSERT(index_or_err(s, 5) == "ERR list index out of bounds")
	ASSERT(index_or_err(s, 0) == "ERR list index out of bounds")
	ASSERT(index_or_err("", 0) == "ERR list index out of bounds")

	var/e = "x€y" // 3-byte char
	ASSERT(e[2] == "€")
	ASSERT(e[3] == "�")
	ASSERT(e[4] == "�")
	ASSERT(e[5] == "y")

	var/smile = "x😀y" // 4-byte char
	ASSERT(length(smile) == 6)
	ASSERT(smile[2] == "😀")
	ASSERT(smile[5] == "�")
	ASSERT(smile[6] == "y")

	// A map reader's check of the last char of a line with non-ASCII text.
	var/line = "\tname = \"Медаль\";"
	ASSERT(line[length(line)] == ";")
