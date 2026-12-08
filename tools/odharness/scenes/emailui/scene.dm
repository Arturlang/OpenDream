// Two players at TGMC's Personal Computer (emails.dm; T17 says its buttons worked for the host only). A link
// sends a Topic to the machine, the machine changes its screen and sends the page again with updateUsrDialog()
// (each mob in view(1) that uses it). The "use" verb opens the page as clicking the machine does. Each Topic is
// written to events_od.txt with the user's key. The second player is a second client (odh.py od-client --second).
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	var/obj/computer/interactee

/obj/computer
	name = "Personal Computer"
	var/screen = 0

/obj/computer/proc/interact(mob/user)
	user.interactee = src
	var/dat
	if(screen == 0)
		dat = "<A href='byond://?src=[ref(src)];open_inbox=1'>Inbox</A>"
	else
		dat = "<span id='state'>INBOX</span> | <A href='byond://?src=[ref(src)];close_inbox=1'>Close</A>"
	user << browse("<html><body><div id='screen'>[screen]</div>[dat]</body></html>", "window=email;size=400x300")
	// TGMC onclose(): closing the window stops the use
	winset(user, "email", "on-close=\".windowclose null\"")

/client/verb/windowclose(atomref as text)
	set hidden = TRUE
	set name = ".windowclose"
	mob.interactee = null

/obj/computer/Topic(href, list/href_list)
	text2file("[usr.key]:[href];", "events_od.txt")
	if(href_list["open_inbox"])
		screen = 1
	else if(href_list["close_inbox"])
		screen = 0
	for(var/mob/M in view(1, src))
		if(M.client && M.interactee == src)
			interact(M)

var/global/obj/computer/the_computer

/world/New()
	..()
	the_computer = new /obj/computer(locate(5, 5, 1))

/mob/Login()
	..()
	loc = locate(4 + (length(clients()) > 1 ? 2 : 0), 5, 1)

/proc/clients()
	. = list()
	for(var/client/C)
		. += C

/mob/verb/use()
	the_computer.interact(src)
