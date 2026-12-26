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
function call(url) {
	if (window.cef_to_byond)
		cef_to_byond("byond://" + url);
	else
		location.href = "byond://" + url;
}
function update(message) {
	var m = JSON.parse(decodeURIComponent(message));
	if (m.type == "open")
		openSay();
}
function openSay() {
	// as tgui windowOpen(): Byond.winset(null, ...) (an empty id goes too), then at once Byond.sendMessage("open")
	call("winset?saywin.is-visible=true&id=");
	call("?saysend=open");
	document.getElementById("t").focus();
}
document.getElementById("t").onkeydown = function(e) {
	if (e.key == "Enter")
	{
		// as tgui-say: the text to the server, the box hidden, focus to the map
		e.preventDefault();
		var t = document.getElementById("t");
		call("?saysend=said_" + encodeURIComponent(t.value));
		t.value = "";
		call("winset?saywin.is-visible=false&id=");
		call("winset?focus=true&id=map");
	}
	if (e.key == "Escape")
	{
		// as tgui windowClose(): three calls in one go
		call("winset?saywin.is-visible=false&id=");
		call("winset?focus=true&id=map");
		call("?saysend=close");
	}
};
</script></body></html>"}, "window=saywin")
	winset(src, "saywin", "is-visible=false")
	// TGMC at login (admin F3/F4 macros): focus on the hidden box. BYOND leaves focus on the map.
	winset(src, "saywin.browser", "focus=true")

// The page's sends (open, close, said_TEXT): said ones to events_od.txt (UI-38 case sayfullscreen)
/client/Topic(href, href_list)
	if(findtext(href_list["saysend"], "said_") == 1)
		text2file(href_list["saysend"], "events_od.txt")
		return
	..()

// TGMC's T key does winset(tgui_say.browser, focus=true) each time: it must take focus back from the map
/client/verb/sayagain()
	set name = "sayagain"
	winset(src, "saywin.browser", "focus=true")

// TGMC's T key exactly: winset(user, null, "command=\".output tgui_say.browser:update <url-encoded json>\"").
// The page's update() decodes the message, as tgui does, and opens the box.
/client/verb/sayopen()
	set name = "sayopen"
	var/message = "%7b%22type%22%3a%22open%22%2c%22payload%22%3a[url_encode(json_encode(list("channel" = "Say")))]%7d"
	winset(src, null, "command=\".output saywin.browser:update [message]\"")
	winset(src, "saywin.browser", "focus=true")

// tgui's browse() options, which hide the window's title bar
/client/verb/saynobar()
	set name = "saynobar"
	src << browse("<html><body>say</body></html>", "window=saywin;can_minimize=0;titlebar=0;can_resize=0")

// TGMC binds Escape (Reset-Held-Keys) and Any (KeyDown) macros
/client/verb/escmacro()
	set name = "escmacro"
	set hidden = TRUE

/client/verb/anymacro(k as text)
	set name = "anymacro"
	set hidden = TRUE

// A bound macro key runs only while no control has the keyboard (typing K in the input must not run it)
/client/verb/kmacro()
	set name = "kmacro"
	set hidden = TRUE
	text2file("kmacro", "events_od.txt")
