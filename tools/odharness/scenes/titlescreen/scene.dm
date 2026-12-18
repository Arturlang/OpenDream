// Bubberstation's (Skyrat modular title_screen) HTML title screen, its sequence as the game does it:
// Login: winset title_browser is-disabled=false;is-visible=true, status_bar hidden; a browse() of the loading page
// into the skin browser "title_browser" (over the map); its last script does location.href = "byond://?src=..;
// title_is_ready=1" while it loads; while the server "initializes", output() to title_browser:append_terminal_text
// and :update_loading_progress (only after title_is_ready); then (game ready: SSticker PREGAME ->
// SStitle.change_title_screen -> show_title_screen) the winsets again and a browse() of the lobby page with its
// buttons (byond://?src=..;observe=1 etc.); observe: winset title_browser is-disabled=true;is-visible=false and
// status_bar is-visible=true. Results to events_od.txt: ready, outputs seen by the page, lobby, observe.

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/var/title_ready = FALSE

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	show_title(FALSE)
	spawn(0)
		var/i = 0
		while(!init_done)
			sleep(3)
			i++
			if(title_ready)
				src << output("<p class='terminal_text'>Initialized step [i]</p>", "title_browser:append_terminal_text")
				src << output(list2params(list(i, 12)), "title_browser:update_loading_progress")
		show_title(TRUE)

var/global/init_done = FALSE

// The case ends the "initialization" (SSticker going to PREGAME)
/mob/verb/initdone()
	set hidden = 1
	init_done = TRUE

/mob/proc/show_title(lobby)
	winset(src, "title_browser", "is-disabled=false;is-visible=true")
	winset(src, "status_bar", "is-visible=false")
	// The game's title image is an /icon when the config has a startup splash
	src << browse(new /icon('tiles.dmi'), "file=loading_screen.gif;display=0")
	// And a plain file by the same form, for a second picture of the page
	src << browse('tiles.dmi', "file=plain_title.png;display=0")
	src << browse(title_html(lobby), "window=title_browser")

/mob/proc/title_html(lobby)
	var/dat = {"<html><head><meta http-equiv="X-UA-Compatible" content="IE=edge"><style>body { background: #000; color: #fff; }</style></head><body>
	<img id="bg" src="loading_screen.gif" class="bg" alt=""><img id="plain" src="plain_title.png" alt="">"}
	if(!lobby)
		dat += {"<div id="terminal"></div><div id="progress">0</div>
		<script language="JavaScript">
			var seen = 0;
			function append_terminal_text(text) { seen++; document.getElementById("terminal").innerHTML += text; }
			function update_loading_progress(c, t) { document.getElementById("progress").innerText = c + "/" + t; }
		</script>"}
	else
		dat += {"<a id="ready" class="menu_button" href='byond://?src=\ref[src];toggle_ready=1'>READY</a>
		<a class="menu_button" href='byond://?src=\ref[src];observe=1'>OBSERVE</a>
		<script language="JavaScript">
			function append_terminal_text() {}
			function update_loading_progress() {}
		</script>"}
	if(!title_ready)
		dat += {"<script>location.href = "byond://?src=\ref[src];title_is_ready=1";</script>"}
	dat += "</body></html>"
	return dat

/mob/Topic(href, href_list)
	if(href_list["title_is_ready"])
		title_ready = TRUE
		text2file("ready", "events_od.txt")
		return
	if(href_list["observe"])
		text2file("observe", "events_od.txt")
		winset(src, "title_browser", "is-disabled=true;is-visible=false")
		winset(src, "status_bar", "is-visible=true")
		return
	..()

// A show_title_screen() that slept in its asset send resumes after the hide: only its browse() is left.
/mob/verb/latebrowse()
	set hidden = 1
	src << browse(title_html(TRUE), "window=title_browser")
