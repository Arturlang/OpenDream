// TGMC's say box: a hidden skin window "tgui_say" with a browser. The T key runs
// ".output tgui_say.browser:update"; the page shows the window with winset and focuses its text box.
// BYOND gives the shown window keyboard focus, so typing and Esc go to the page.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/client/New()
	. = ..()
	src << browse({"<html><body style="margin:0"><textarea id="t"></textarea><script>
function openSay() {
	location.href = "byond://winset?saywin.is-visible=true";
	document.getElementById("t").focus();
}
document.getElementById("t").onkeydown = function(e) {
	if (e.key == "Escape")
		location.href = "byond://winset?saywin.is-visible=false&map.focus=true";
};
</script></body></html>"}, "window=saywin")
	winset(src, "saywin", "is-visible=false")

// TGMC's T key does winset(tgui_say.browser, focus=true) each time: it must take focus back from the map
/client/verb/sayagain()
	set name = "sayagain"
	winset(src, "saywin.browser", "focus=true")
