// titlebar, can-close, can-minimize and can-resize set by winset on the main window, a skin window and browse() popups.
// Each step waits until the file step_N.txt exists.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1

/mob/proc/set_all(params)
	for(var/window in list("mainwindow", "boxwin", "barpop", "nobarpop"))
		winset(src, window, params)

/mob/proc/page(title, name, options)
	src << browse("<html><head><title>[title]</title></head><body>[title]</body></html>", "window=[name];[options]")

/mob/Login()
	..()
	winset(src, "boxwin", "pos=350,320;is-visible=true")
	page("Barpop", "barpop", "size=250x150;titlebar=1")
	page("Nobarpop", "nobarpop", "size=260x160;titlebar=0;can_close=0;can_minimize=0;can_resize=0")
	var/list/steps = list("titlebar=false", "titlebar=true", "can-close=false", "can-close=true", "can-minimize=false", "can-minimize=true", "can-resize=false", "can-resize=true",
		"titlebar=false;can-close=false", "browse without options", "browse with the other titlebar")
	for(var/i in 1 to steps.len)
		fdel("step_[i].txt")
	fdel("events_[ENGINE].txt")
	text2file("ready", "events_[ENGINE].txt")
	for(var/i in 1 to steps.len)
		while(!fexists("step_[i].txt"))
			sleep(2)
		if(i <= 9)
			set_all(steps[i])
		else
			page("Barpop", "barpop", i == 10 ? "" : "titlebar=0;can_close=0;can_minimize=0;can_resize=0")
			page("Nobarpop", "nobarpop", i == 10 ? "" : "titlebar=1")
		text2file("done [steps[i]]", "events_[ENGINE].txt")
