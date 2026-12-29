// input() as file, icon and sound, and verb arguments of those types. Answers are logged to events_od.txt as
// "<verb>=<answer>".
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'

/obj/frame
	layer = 5

/var/global/allow = 1

/proc/ev(t)
	text2file("[t]", "events_od.txt")

/proc/describe(F)
	if(isnull(F))
		return "null"
	if(!isfile(F))
		return "not a file"
	fdel("copy_od.bin")
	fcopy(F, "copy_od.bin")
	return "[F] [length(F)] [md5(F)] icon=[isicon(F)] same=[md5(file("copy_od.bin")) == md5(F)]"

/client/AllowUpload(filename, filelength)
	ev("allow [filename] [filelength]")
	if(allow == 2)
		CRASH("AllowUpload broke")
	return allow

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	fdel("events_od.txt")
	ev("login")

/mob/verb/setallow(n as num)
	allow = n
	ev("setallow")

/mob/verb/askfile()
	ev("askfile=[describe(input(src, "Pick a file", "File") as null|file)]")

/mob/verb/askfilenonull()
	ev("askfilenonull=[describe(input(src, "Pick a file", "File") as file)]")

/mob/verb/askicon()
	var/I = input(src, "Pick an icon", "Icon") as null|icon
	var/obj/frame/O = locate() in world
	if(!O)
		O = new(locate(5, 5, 1))
	O.icon = I
	ev("askicon=[describe(I)]")

/mob/verb/asksound()
	var/S = input(src, "Pick a sound", "Sound") as null|sound
	ev("asksound=[describe(S)]")
	if(S)
		src << sound(S, 0, 0, 77, 1)

/mob/verb/askmixed()
	var/T = input(src, "Type it or pick a file", "Mixed") as null|text|file
	ev("askmixed=[istext(T) ? "text [T]" : describe(T)]")

/mob/verb/argfile(F as file, n as num)
	ev("argfile=[describe(F)] n=[n]")

/mob/verb/argicon(I as null|icon)
	ev("argicon=[describe(I)]")

// An upload must never overwrite the game's own files, no matter its name
/mob/verb/asknamed()
	var/F = input(src, "Pick a file", "File") as null|file
	fdel("victim_od.txt")
	text2file("mine", "victim_od.txt")
	F << "changed"
	var/deleted = 0
	try
		deleted = fdel(F)
	catch
		deleted = "refused"
	ev("asknamed=[F] del=[deleted] exists=[isnull(fexists(F)) ? "null" : fexists(F)] victim=[file2text("victim_od.txt") == "mine\n"]")
