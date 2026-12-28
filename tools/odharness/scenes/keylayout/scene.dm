// The key name a settings page sees must be the same as the one from the Any macro. The page reads keys like TGMC's
// ButtonKeybind, which sends event.key in upper case to Topic().
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1

var/global/bind_page = {"<html><head></head><body>
<button id='b'>bind</button><input id='t'>
<script>
var b = document.getElementById('b');
b.addEventListener('keydown', function(e) {
	e.preventDefault();
	BYOND.topic({page: e.key.toUpperCase() + ' ' + e.keyCode});
});
</script></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(bind_page, "window=bindbrowser")

/client/Topic(href, list/href_list)
	if(href_list["page"])
		world.log << "KEYS page [href_list["page"]]"

/client/verb/keyDown(key as text)
	set hidden = 1
	world.log << "KEYS macro [key]"
