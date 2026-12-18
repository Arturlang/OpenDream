// UI-39 (TGMC sleeper console vs the say box): a browse() window that is open and sent its page again (the sleeper's
// datum/browser re-sends on each update) must not take the keyboard from the control the player types in: the input
// bar, or a say box page in a browser control. A browse() that opens a window gives it the keys, as BYOND shows a
// new window activated.
// "saybrowser": a page with a text box (the say box); verbs sleeper (open the window), refresh N (N page re-sends,
// 2 ticks apart), sleeperclose (browse(null)).

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/say_page = {"<html><body style='margin:0;background:#333'>
<textarea id='t' style='width:300px;height:40px'></textarea>
</body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(say_page, "window=saybrowser")

/mob/var/sleeper_n = 0

/mob/proc/sleeper_page()
	sleeper_n++
	src << browse("<html><head><title>Sleeper Console</title></head><body><p>Occupant health [sleeper_n]</p><input id='x'></body></html>", "window=sleeper;size=300x200")

/mob/verb/sleeper()
	set hidden = 1
	sleeper_page()
	world.log << "SLEEPER open"

/mob/verb/refresh(n as num)
	set hidden = 1
	for(var/i in 1 to n)
		sleeper_page()
		sleep(2)
	world.log << "REFRESH done [n]"

/mob/verb/sleeperclose()
	set hidden = 1
	src << browse(null, "window=sleeper")
	world.log << "SLEEPER closed"

/mob/verb/typed(t as text)
	set hidden = 1
	world.log << "TYPED [t]"
