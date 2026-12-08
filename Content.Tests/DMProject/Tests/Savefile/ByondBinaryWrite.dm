// OpenDream writes BYOND's binary savefile format: __od_savefile_convert(path, "byond" or "opendream").
// That BYOND 516 reads these files: E:/ToolData/AI-tools/opendream/byondsav/od_to_byond.py.
#ifndef BSAV_DIR
#define BSAV_DIR "byond/"
#endif

/proc/bsavw_bytes(path)
	return length(file(path))

/proc/RunTest()
#ifdef OPENDREAM
	fdel("bsavw/")
	for(var/name in list("values", "lists", "dirs", "objects", "files", "tgmc_prefs"))
		var/path = "bsavw/[name].sav"
		ASSERT(fcopy(BSAV_DIR + name + ".sav", path))
	ASSERT(__od_savefile_convert("bsavw/", "opendream") == 6)
	ASSERT(fexists("bsavw/values.sav.byond.bak"))
	ASSERT(__od_savefile_convert("bsavw/", "opendream") == 0) // already in that form
	ASSERT(copytext(file2text("bsavw/lists.sav"), 1, 22) == "// OpenDream savefile")
	ASSERT(__od_savefile_convert("bsavw/", "byond") == 6)
	ASSERT(fexists("bsavw/values.sav.od.bak"))
	for(var/name in list("values", "lists", "dirs", "objects", "files", "tgmc_prefs"))
		var/savefile/S = new("bsavw/[name].sav")
		var/got = replacetext(S.ExportText("/"), ascii2text(13), "")
		var/want = replacetext(file2text(BSAV_DIR + name + ".txt"), ascii2text(13), "")
		del(S)
		if(got != want)
			CRASH("[name]: ExportText after byond -> opendream -> byond differs:\n[got]\n--- BYOND:\n[want]")
	// BYOND's own bytes for a file BYOND wrote in tree order
	ASSERT(bsavw_bytes("bsavw/lists.sav") == bsavw_bytes(BSAV_DIR + "lists.sav"))
	ASSERT(md5(file("bsavw/tgmc_prefs.sav")) == md5(file(BSAV_DIR + "tgmc_prefs.sav")))

	// One file; a file that is not a savefile is left as it is
	text2file("not a savefile", "bsavw/text.sav")
	var/text_md5 = md5(file("bsavw/text.sav"))
	ASSERT(__od_savefile_convert("bsavw/text.sav", "byond") == 0)
	ASSERT(md5(file("bsavw/text.sav")) == text_md5)
	var/error
	try
		__od_savefile_convert("bsavw/", "json")
	catch(var/exception/e)
		error = "[e]"
	ASSERT(findtext(error, "format must be"))
	fdel("bsavw/")
#endif
