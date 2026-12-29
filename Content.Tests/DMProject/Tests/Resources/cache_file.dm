// A cached file only shares its name with the file on disk (BYOND 516.1686)

/proc/RunTest()
	fdel("cache_file.txt")
	text2file("one", "cache_file.txt")
	var/F = fcopy_rsc("cache_file.txt")
	fdel("cache_file.txt")
	text2file("other", "cache_file.txt")

	ASSERT("[F]" == "cache_file.txt")
	ASSERT(isfile(F))
	ASSERT(isnull(fexists(F)))
	ASSERT(findtext(file2text(F), "one") == 1)

	F << "more"
	ASSERT(findtext(file2text(F), "more") == 0)
	ASSERT(findtext(file2text("cache_file.txt"), "more") == 0)

	var/error
	try
		fdel(F)
	catch(var/exception/e)
		error = e.name
	ASSERT(error == "bad file")
	ASSERT(fexists("cache_file.txt"))

	ASSERT(fcopy_rsc("cache_file.txt") != F)
	ASSERT(fcopy_rsc(F) == F)
	fdel("cache_file.txt")
