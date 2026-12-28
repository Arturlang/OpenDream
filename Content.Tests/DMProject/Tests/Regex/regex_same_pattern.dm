// Regexes made from the same pattern and flags keep their own state

/proc/RunTest()
	var/regex/A = regex("(\\w)x", "g")
	var/regex/B = regex("(\\w)x", "g")
	ASSERT(A != B)
	ASSERT(A.Find("ax bx") == 1)
	ASSERT(A.next == 3)
	ASSERT(isnull(B.index) && isnull(B.match) && isnull(B.next) && isnull(B.group))
	ASSERT(B.Find("  cx") == 3)
	ASSERT(A.index == 1 && A.match == "ax" && A.group[1] == "a")
	ASSERT(B.index == 3 && B.match == "cx" && B.group[1] == "c")
	ASSERT(A.Find("ax bx") == 4)
	ASSERT(A.group[1] == "b" && B.group[1] == "c")

	// Same pattern, different flags
	var/regex/plain = regex("^b")
	var/regex/ignore = regex("^b", "i")
	var/regex/lines = regex("^b", "m")
	var/regex/all = regex("^b", "gim")
	var/text = "B\nb\nB"
	ASSERT(plain.Find(text) == 0)
	ASSERT(ignore.Find(text) == 1)
	ASSERT(lines.Find(text) == 3)
	ASSERT(all.Replace(text, "-") == "-\n-\n-")
	ASSERT(ignore.Replace(text, "-") == "-\nb\nB")
	ASSERT(plain.Replace(text, "-") == text)
	ASSERT(plain.flags != ignore.flags)

	// Overflow the regex cache, then use the first ones again
	for(var/i in 1 to 3000)
		var/regex/R = regex("n([i])$")
		ASSERT(R.Find("n[i]") == 1 && R.group[1] == "[i]")
	ASSERT(A.Find("zx") == 1 && A.group[1] == "z")
	ASSERT(regex("^b", "i").Find(text) == 1)
	ASSERT(regex("^b").Find(text) == 0)
