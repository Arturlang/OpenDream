// T19 (TGMC chat autoscroll): the chat page loads into "browseroutput", on a pane that is not shown yet; the page
// then shows it (winset of the child's left). tgchat finds its scroll box at its first render: the nearest parent
// with a scrollbar (scrollWidth < offsetWidth), else window, and window never scrolls. OD's hidden browser was
// 1x1 px until shown, and 1x1 again for up to 2 s while the pane was put in the child, so a first render in
// that time found no scrollbar. BYOND lays the page out at the control's size. The page tells its size, the
// scrollbar test and the smallest size it had, at load and 1 s later (byond://odlog).
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/chat_page = {"<html><head><style>html,body{margin:0;height:100%;overflow:hidden;}
#box{height:100%;overflow-y:scroll;}</style>
<script>
var minW = 100000, minH = 100000;
function seen() { minW = Math.min(minW, window.innerWidth); minH = Math.min(minH, window.innerHeight); }
window.addEventListener("resize", seen);
function report(when) {
	var b = document.getElementById("box");
	seen();
	var t = when + " " + window.innerWidth + "x" + window.innerHeight + " scrollbar=" + (b.scrollWidth < b.offsetWidth) + " min=" + minW + "x" + minH;
	(new Image()).src = "byond://odlog?text=" + encodeURIComponent("probe:" + t);
}
window.addEventListener("DOMContentLoaded", function() {
	report("load");
	location.href = "byond://winset?id=legacy_output_selector&left=output_browser";
	setTimeout(function() { report("later"); }, 1000);
});
</script></head><body><div id="box"><p>chat</p></div></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(chat_page, "window=browseroutput")
