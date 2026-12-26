// The title bar when a page or prompt has no title. /tg/'s tg_alert() (the "Fix chat" verb) opens a page without a
// <title> in a window named after the player, the message and a random number.
// Each popup has its own width and each prompt its own message, so the test can tell them apart.
#ifdef OPENDREAM
#define FIRST_WAIT 30
#else
#define FIRST_WAIT 100 // DreamSeeker's browser starts slower
#endif

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/proc/page(name, width, html, options = "")
	src << browse(html, "window=[name];size=[width]x120;[options]")

/mob/proc/report(name)
	world.log << "WINTITLE [name] '[winget(src, name, "title")]'"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	// Sent like in /datum/browser/modal/alert
	page("johnflemingdidthatwork18118032", 350, {"
		<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01 Transitional//EN" "http://www.w3.org/TR/html4/loose.dtd">
<html>
	<head>
		<meta http-equiv='Content-Type' content='text/html; charset=UTF-8'>
		<meta http-equiv='X-UA-Compatible' content='IE=edge'>
	</head>
	<body scroll=auto>
		<div class='uiWrapper'>
			<div class='uiContent'><center><b>Did that work?</b></center></div>
		</div>
	</body>
</html>"}, "can_close=1;can_minimize=1;can_maximize=0;can_resize=1;titlebar=1;")
	page("t_titled", 380, "<html><head><title>Page title</title></head><body>titled</body></html>")
	page("t_none", 410, "<html><body>no title tag</body></html>")
	page("t_empty", 440, "<html><head><title></title></head><body>empty title</body></html>")
	page("t_blank", 470, "<html><head><title>   </title></head><body>blank title</body></html>")
	page("t_text", 500, "just text")
	page("t_winset", 530, "<html><body>title by winset</body></html>")
	page("t_winset_titled", 560, "<html><head><title>Page title</title></head><body>titled, then winset</body></html>")
	page("t_again", 590, "<html><head><title>First page</title></head><body>first</body></html>")
	page("t_script", 620, "<html><body><script>setTimeout(function() { document.title = 'Set by script'; }, 1500)</script>title by script</body></html>")
	page("t_early", 650, "<html><body>title by winset before the page loads</body></html>")
	winset(src, "t_early", "title=\"Early title\"")
	page("t_early_titled", 680, "<html><head><title>Page title</title></head><body>titled, winset before it loads</body></html>")
	winset(src, "t_early_titled", "title=\"Early title\"")
	spawn(FIRST_WAIT)
		winset(src, "t_winset", "title=\"Winset title\"")
		winset(src, "t_winset_titled", "title=\"Winset title\"")
		page("t_again", 590, "<html><body>second, no title</body></html>")
		sleep(30)
		for(var/name in list("johnflemingdidthatwork18118032", "t_titled", "t_none", "t_empty", "t_blank", "t_text", "t_winset", "t_winset_titled", "t_again", "t_script", "t_early", "t_early_titled"))
			report(name)
		world.log << "WINTITLE done"
		prompts()

/mob/proc/prompts()
	spawn() alert(src, "alert title", "Title", "Yes")
	spawn() alert(src, "alert empty", "", "Yes", "No, switch to old ui")
	spawn() alert(src, "alert null", null, "Yes")
	spawn() alert(src, "alert none")
	spawn() alert("alert usr none")
	spawn() input(src, "text title", "Title") as text|null
	spawn() input(src, "text empty", "") as text|null
	spawn() input(src, "text null", null) as text|null
	spawn() input(src, "text none") as text|null
	spawn() input("text usr none") as text|null
	spawn() input(src, "message none") as message|null
	spawn() input(src, "num empty", "") as num|null
	spawn() input(src, "num none") as num|null
	spawn() input(src, "color title", "Title") as color|null
	spawn() input(src, "color none") as color|null
	spawn() input(src, "list title", "Title") as null|anything in list("a", "b")
	spawn() input(src, "list empty", "") as null|anything in list("a", "b")
	spawn() input(src, "list null", null) as null|anything in list("a", "b")
	spawn() input(src, "list none") as null|anything in list("a", "b")
