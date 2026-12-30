// Savefiles that BYOND wrote (its binary format) are read. byond/<name>.sav was written by BYOND 516, byond/<name>.txt
// is its ExportText("/") there (made by E:/ToolData/AI-tools/opendream/byondsav/make_fixtures.py). Passes on BYOND too.
#ifndef BSAV_DIR
#define BSAV_DIR "byond/"
#endif

/datum/thing
	var/a = 1
	var/b = "x"
	var/list/l
	var/datum/thing/other

/obj/item
	var/n = 0

/proc/bsav_open(name)
	var/work = "bsav_[name].sav"
	bsav_clean(name)
	ASSERT(fcopy(BSAV_DIR + name + ".sav", work))
	return new /savefile(work)

/proc/bsav_clean(name)
	fdel("bsav_[name].sav")
	fdel("bsav_[name].sav.byond.bak")
	fdel("bsav_[name]_bad_000.sav")
	fdel("bsav_[name]_bad_000.txt")

// Compared as they are: long lists over more lines, and object("",N) with N the byte offset of the list in the binary data
/proc/bsav_norm(t)
	return replacetext(t, ascii2text(13), "")

/proc/bsav_export(name)
	var/savefile/S = bsav_open(name)
	var/got = bsav_norm(S.ExportText("/"))
	var/want = bsav_norm(file2text(BSAV_DIR + name + ".txt"))
	del(S)
	if(got != want)
		CRASH("[name]: ExportText differs:\n[got]\n--- BYOND:\n[want]")

/proc/RunTest()
	for(var/name in list("values", "lists", "dirs", "objects", "files", "tgmc_prefs"))
		bsav_export(name)

	var/savefile/S = bsav_open("values")
	var/a
	var/b
	S >> a
	S >> b
	ASSERT(a == 9 && b == "root")
	ASSERT(S["int"] == 123456 && S["float"] == 2.5 && S["neg"] == -3 && S["zero"] == 0)
	ASSERT(S["big"] == 1e30 && S["small"] == 1e-30)
	var/nan = S["nan"]
	ASSERT(isnum(nan) && nan != nan)
	ASSERT(S["inf"] == 1e300*1e300 && S["ninf"] == -1e300*1e300)
	ASSERT(S["empty"] == "" && S["text"] == "abc")
	ASSERT(S["escapes"] == "q\"b\\n\n\[x\]")
	ASSERT(S["utf8"] == "\xe9\u20ac\u4e2d")
	ASSERT(length(S["long"]) == 300)
	ASSERT(isnull(S["null"]) && ("null" in S.dir))
	ASSERT(S["type"] == /datum/thing)
	var/vector/V = S["vector"]
	ASSERT(V.x == 1 && V.y == 2 && V.z == 3)
	S.cd = "/stream"
	var/c
	S >> a
	S >> b
	S >> c
	ASSERT(a == 2 && b == "two" && isnull(c))
	del(S)

	S = bsav_open("lists")
	var/list/L = S["empty"]
	ASSERT(islist(L) && !length(L))
	L = S["plain"]
	ASSERT(length(L) == 3 && L[1] == 1 && L[2] == "a" && isnull(L[3]))
	L = S["assoc"]
	ASSERT(length(L) == 4 && L["a"] == 1 && L[3] == 4 && isnull(L["c"]))
	var/list/inner = L["b"]
	ASSERT(inner[2] == 3)
	L = S["k1k"]
	ASSERT(L[2] == 2 && L["a"] == 1 && L["c"] == 3)
	L = S["kkk1"]
	ASSERT(length(L) == 4 && L["c"] == 3 && L[4] == 4)
	L = S["11k"]
	ASSERT(L[1] == 1 && L[2] == 2 && L["a"] == 3)
	L = S["typekeys"]
	ASSERT(L[/datum] == /datum/thing)
	var/matrix/M = S["matrix"]
	ASSERT(istype(M) && M.a == 1 && M.f == 6)
	L = S["sameref"]
	ASSERT(L[1] == L[2])
	L = S["selfref"]
	ASSERT(L[1] == L && L[2] == 5)
	L = S["bigassoc"]
	ASSERT(length(L) == 40 && L["k40"] == 40)
	del(S)

	// ImportText() of BYOND's text: object("",N) by byte offset, lists over more lines
	S = new
	S.ImportText("/", file2text(BSAV_DIR + "lists.txt"))
	L = S["sameref"]
	ASSERT(L[1] == L[2] && L[1][1] == 1)
	L = S["selfref"]
	ASSERT(L[1] == L && L[2] == 5)
	L = S["bigassoc"]
	ASSERT(length(L) == 40 && L["k40"] == 40)
	del(S)

	S = bsav_open("dirs")
	ASSERT(S["x/y/z/v"] == 5 && S["x/w"] == 6 && S["p"] == 1 && S["p/c"] == 2)
	ASSERT(S["with space"] == 2 - 1 && S["\xe9t\xe9"] == 2 && S[".dot"] == 3)
	ASSERT(!("gone" in S.dir) && !("gone2" in S.dir))
	ASSERT(S["grow"] == "a much longer text than before, to move the block" && S["after"] == 8)
	del(S)

	S = bsav_open("objects")
	var/datum/thing/T = S["datum"]
	ASSERT(istype(T) && T.a == 5 && T.l[2] == 2)
	L = S["twice"]
	ASSERT(istype(L[1], /datum/thing) && L[1] == L[2])
	T = S["cycle"]
	ASSERT(T.other.other == T)
	L = S["refs/b"]
	var/datum/thing/T1 = L[1]
	ASSERT(T1.other == L[2])
	var/obj/item/I = S["atom"]
	ASSERT(istype(I) && I.n == 3 && I.name == "thing")
	var/icon/IC = S["icon"]
	ASSERT(istype(IC) && IC.Width() == 4)
	var/sound/SO = S["sound"]
	ASSERT(istype(SO) && length(SO.file) == 21)
	del(S)

	S = bsav_open("files")
	var/f = S["dmi"]
	ASSERT(isfile(f) && length(f) == 202 && "[f]" == "x.dmi")
	f = S["txt"]
	ASSERT(isfile(f) && file2text(f) == "hello file\n" && "[f]" == "a.txt")
	L = S["list"]
	ASSERT(isfile(L[1]) && length(L[2]) == 11)
	del(S)

	// The structure of TGMC's preferences.sav
	S = bsav_open("tgmc_prefs")
	S.cd = "/"
	var/version
	S["version"] >> version
	ASSERT(version == 46)
	ASSERT(S["pixel_size"] == 0.5 && S["ooccolor"] == "#b82e00")
	var/list/binds
	S["key_bindings"] >> binds
	ASSERT(length(binds) == 3 && binds["W"][2] == "Move north" && length(binds["F3"]) == 0)
	L = S["stim_sequences"]
	ASSERT(L["combo"][1] == "/datum/stim/a")
	S.cd = "/character2"
	var/real_name
	S["real_name"] >> real_name
	ASSERT(real_name == "John Doe" && S["age"] == 30 && S["job_preferences"]["Squad Engineer"] == 2)
	ASSERT(S["flavor_text"] == "Line one\nLine \"two\" with \xe9")
	S.cd = "/loadouts"
	ASSERT(S["loadout_version"] == 13 && S["DefaultSquad Marine"] == "{\"type\":\"/datum/loadout\",\"name\":\"Default\"}")
	// A write keeps all that was read; OpenDream keeps BYOND's file as name.byond.bak
	S.cd = "/"
	S["version"] << 47
	del(S)
	S = new("bsav_tgmc_prefs.sav")
	ASSERT(S["version"] == 47 && S["character2/real_name"] == "John Doe" && length(S["key_bindings"]) == 3)
	del(S)
#ifdef OPENDREAM
	ASSERT(fexists("bsav_tgmc_prefs.sav.byond.bak"))
	ASSERT(length(file("bsav_tgmc_prefs.sav.byond.bak")) == length(file(BSAV_DIR + "tgmc_prefs.sav")))
#endif

	// Appearances in both of BYOND's formats, with references. The older format has no color or plane.
	for(var/form in list("looks", "looks_old"))
		S = bsav_open(form)
		L = S["obj/.0/overlays"]
		ASSERT(length(L) == 5 && L[2]:icon_state == "text" && L[3]:icon_state == "text")
		ASSERT("[L[1]:icon]" == "x.dmi" && "[L[4]:icon]" == "x.dmi" && L[4]:layer == 7 && L[4]:pixel_x == 3)
		ASSERT(L[4]:color == (form == "looks" ? "#123456" : null))
		L = S["obj/.0/underlays"]
		ASSERT(length(L) == 1 && L[1]:icon_state == "text")
		L = S["list"]
		ASSERT(length(L) == 4 && L[2]:icon_state == "text" && "[L[4]]" == "x.dmi")
		del(S)

	// A damaged file (cut inside a block): what comes before the damage is read. The file is kept as
	// name_bad_000.sav, and what was read as name_bad_000.txt (BYOND: when it reads the damage; OpenDream: at open).
	S = bsav_open("damaged")
	T = S["datum"]
	ASSERT(istype(T) && T.a == 5)
	ASSERT(("cycle" in S.dir) && isnull(S["cycle/.0/type"]))
	S["new"] << 1
	del(S)
	ASSERT(fexists("bsav_damaged_bad_000.sav") && length(file("bsav_damaged_bad_000.sav")) == 400)
	ASSERT(findtext(file2text("bsav_damaged_bad_000.txt"), "type = /datum/thing"))
	S = new("bsav_damaged.sav")
	ASSERT(S["new"] == 1 && S["datum/.0/a"] == 5)
	del(S)

	for(var/name in list("values", "lists", "dirs", "objects", "files", "tgmc_prefs", "looks", "looks_old", "damaged"))
		bsav_clean(name)
