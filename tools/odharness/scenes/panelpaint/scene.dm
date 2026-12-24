// A browser panel and a browse() popup that repaint all or parts of their page (client case panelpaint)
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/paint_page = {"<html><head><title>paintpop</title><style>html,body{margin:0;height:100%;overflow:hidden;background:#204060;}
#box{position:fixed;left:40px;top:30px;width:50px;height:40px;background:#c06020;}
#low{position:fixed;right:0;bottom:0;width:30px;height:20px;background:#c0c020;}</style>
<script>
function box(c) { document.getElementById("box").style.background = c; }
function burst(n, last) {
	var i = 0;
	var t = setInterval(function() {
		i++;
		box(i >= n ? last : (i % 2 ? "#ffffff" : "#000000"));
		if (i >= n)
			clearInterval(t);
	}, 16);
}
</script></head><body><div id="box"></div><div id="low"></div></body></html>"}

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	src << output(paint_page, "panel")
	src << browse(paint_page, "window=paintpop;size=300x200")

/mob/verb/panelsize(size as text)
	winset(src, "panel", "size=[size]")

/mob/verb/popplace(pos as text)
	winset(src, "paintpop", "pos=[pos]")

/mob/verb/popsize(size as text)
	winset(src, "paintpop", "size=[size]")
