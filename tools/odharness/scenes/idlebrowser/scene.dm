// PERF-16 part 3: a browser control that is not shown kept painting at 60 frames a second (/tg/'s tgui_say window:
// 62 a second, hidden). Now it paints 10 frames a second until shown. Both browsers get a page with a running CSS animation;
// "hiddenwin" starts hidden. Verbs: showwin, hidewin. The page logs its timer ticks (a hidden page's timers must run
// as before: probe:tick N lines in the server log).

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/anim_page = {"<html><head><style>
@keyframes spin { from { transform: rotate(0deg); } to { transform: rotate(360deg); } }
body { margin: 0; background: #224; }
#b { width: 60px; height: 60px; margin: 40px; background: #ee4; animation: spin 1s linear infinite; }
</style><script>
var n = 0;
setInterval(function() { n++; if (n % 10 == 0) (new Image()).src = "byond://odlog?text=" + encodeURIComponent("probe:WHICH tick " + n); }, 100);
</script></head><body><div id="b"></div></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(replacetext(anim_page, "WHICH", "shown"), "window=shownbrowser")
	src << browse(replacetext(anim_page, "WHICH", "hidden"), "window=hiddenbrowser")

/mob/verb/showwin()
	set hidden = 1
	winset(src, "hiddenwin", "is-visible=true")

/mob/verb/hidewin()
	set hidden = 1
	winset(src, "hiddenwin", "is-visible=false")
