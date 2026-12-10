// TG-21 (HTML windows have no Ctrl+F). BYOND 516 shows pages in WebView2: Ctrl+F that the page does not use opens
// the find bar. Here: browser "page" with "apple" 3 times; the page counts its keydowns (keys) and takes Ctrl+F
// itself when block is set.
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/find_page = {"<html><head><style>body{font:14px sans-serif;margin:8px;}</style></head><body>
<p>apple one</p><p>pear</p><p>apple two</p><p>plum</p><p>apple three</p>
<script>
var keys = 0, block = false;
document.addEventListener("keydown", function(e) {
	keys++;
	if (block && e.ctrlKey && e.keyCode == 70)
		e.preventDefault();
});
</script></body></html>"}

/mob/Login()
	..()
	loc = locate(3, 3, 1)
	src << output(find_page, "page")
	winset(src, "page", "focus=true")
