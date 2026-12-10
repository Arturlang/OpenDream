// /tg/'s Tab (TG-46): the chat bar is an <input> in the tgui panel (browser output_browser.browseroutput).
// SSinput.macro_set and client/set_macros() copied from tg master (code/controllers/subsystem/input.dm,
// code/modules/keybindings/setup.dm). The page acts as tgui-panel's CommandBar: "verbs/focus" focuses the bar,
// Tab in the bar does Byond.winset("map", {focus: true}). Log: events_<engine>.txt.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif
#define TGUI_PANEL_FOCUS_MESSAGE "%7b%22type%22%3a%22verbs/focus%22%2c%22payload%22%3anull%7d"
#define TGUI_PANEL_CLEAR_MESSAGE "%7b%22type%22%3a%22verbs/clear%22%2c%22payload%22%3anull%7d"

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "white"

var/list/macro_set = list(
	"Any" = "\"KeyDown \[\[*\]\] \[\[map.mouse-pos\]\] \[\[map.size\]\]\"",
	"Any+UP" = "\"KeyUp \[\[*\]\] \[\[map.mouse-pos\]\] \[\[map.size\]\]\"",
	"Back" = "\".output output_browser.browseroutput:update [TGUI_PANEL_CLEAR_MESSAGE]\\n.winset \\\"input.text=\\\"\\\"\\\"\"",
	"Tab" = "\".output output_browser.browseroutput:update [TGUI_PANEL_FOCUS_MESSAGE]\\n.winset \\\"output_browser.browseroutput.focus=true?map.focus=true:output_browser.browseroutput.focus=true\\\"\"",
)

/client/proc/erase_all_macros()
	var/erase_output = ""
	var/list/macros = params2list(winget(src, "default.*", "command"))
	for(var/k in 1 to length(macros))
		var/list/split_name = splittext(macros[k], ".")
		erase_output = "[erase_output];[split_name[1]].[split_name[2]].parent=null"
	winset(src, null, erase_output)

/client/proc/set_macros()
	erase_all_macros()
	for(var/k in 1 to length(macro_set))
		var/key = macro_set[k]
		winset(src, "default-\ref[key]", "parent=default;name=[key];command=[macro_set[key]]")

/client/verb/keyDown(_key as text, x as num, y as num, w as num, h as num)
	set instant = TRUE
	set hidden = TRUE
	note("down [_key]")

/client/verb/keyUp(_key as text, x as num, y as num, w as num, h as num)
	set instant = TRUE
	set hidden = TRUE

/client/Topic(href, list/href_list)
	if(href_list["tabev"])
		note("page [href_list["tabev"]]")
		return
	..()

/client/verb/say(t as text)
	note("say [t]")

/mob/Login()
	..()
	fdel("events_[ENGINE].txt")
	loc = locate(4, 4, 1)
	src << browse({"<html><body style="margin:0;background:#222"><input id="cb" style="width:90%"><script>
function call(url) {
	if (window.cef_to_byond)
		cef_to_byond("byond://" + url);
	else
		location.href = "byond://" + url;
}
var cb = document.getElementById("cb");
function update(message) {
	var m;
	try { m = JSON.parse(message); } catch (e) { m = JSON.parse(decodeURIComponent(message)); }
	call("?tabev=update%20" + m.type);
	if (m.type == "verbs/focus")
		cb.focus();
	if (m.type == "verbs/clear")
		cb.value = "";
}
cb.onfocus = function() { call("?tabev=focus"); };
cb.onblur = function() { call("?tabev=blur"); };
cb.onkeydown = function(e) {
	call("?tabev=key%20" + encodeURIComponent(e.key));
	if (e.key == "Tab") {
		e.preventDefault();
		cb.blur();
		call("winset?focus=true&id=map");
	} else if (e.key == "Enter") {
		e.preventDefault();
		call("?tabev=enter%20" + encodeURIComponent(cb.value));
		cb.value = "";
	} else if (e.key == "Escape") {
		e.preventDefault();
		cb.value = "";
	}
};
call("?tabev=loaded");
</script></body></html>"}, "window=browseroutput")
	client.set_macros()
	winset(src, null, "map.focus=true")
	note("macros [winget(src, "default.*", "name")]")
	spawn(1)
		watch_focus()

// For the BYOND recording: notes each change of the focus as winget reads it. mapfocus.txt: winset map.focus=true
// (what the page's Tab does), for a driver that cannot post keys into the page.
/mob/proc/watch_focus()
	var/last = ""
	while(client)
		if(fexists("mapfocus.txt"))
			fdel("mapfocus.txt")
			winset(src, null, "map.focus=true")
		var/now = "focus map=[winget(src, "map", "focus")] browser=[winget(src, "output_browser.browseroutput", "focus")] input=[winget(src, "input", "focus")]"
		if(now != last)
			note(now)
			last = now
		sleep(1)

// The harness asks for the focus as winget reads it
/client/verb/whofocus()
	set hidden = TRUE
	note("focus map=[winget(src, "map", "focus")] browser=[winget(src, "output_browser.browseroutput", "focus")] input=[winget(src, "input", "focus")]")

/client
	fps = 60
