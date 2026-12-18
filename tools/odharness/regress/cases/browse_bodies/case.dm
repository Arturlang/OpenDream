// browse() bodies (Bubberstation's title screen: src << browse(SStitle.current_title_screen, "file=loading_screen.gif;
// display=0") where current_title_screen is an /icon when the config has a startup splash). OD threw "Invalid
// browse() body: expected resource or string, got /icon", which ended update_title_screen() before its lobby
// browse(): the lobby buttons never came. The DM reference: the body is HTML text, a file, or null; an /icon goes
// as its file. Golden by hand (no BYOND run): each body gives no runtime.
/proc/try_browse(name, body)
	try
		world << browse(body, "file=[name].dat;display=0")
		regress_log(name, "ok")
	catch(var/exception/e)
		regress_log(name, "runtime [e.name]")

/proc/regress_run()
	var/icon/I = new('icon.dmi')
	try_browse("icon object", I)
	try_browse("icon file", 'icon.dmi')
	text2file("<p>page</p>", "page.html")
	try_browse("file", file("page.html"))
	try_browse("text", "<html><body>text</body></html>")
	try_browse("null", null)
	fdel("page.html")
