// TG-48: a pooled TGUI window is opened again and again with another size, as /tg/'s tgui does: the page draws
// the new content, hides the window, gets pos, then sets size, pos and is-visible in one go. The window must show
// the page at its new size with no mouse move. OD showed white where the new size was larger than the old one.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/tgw_page = {"<html><head><style>
html,body{margin:0;height:100%;background:#202020;color:#fff;font:12px sans-serif;}
.win{position:fixed;left:0;top:0;width:400px;height:331px;background:#2a2a2a;}
.bar{height:32px;background:#363636;}
.btn{display:inline-block;margin:8px;padding:2px 30px;background:#22aa66;}
input{background:#111;color:#fff;border:1px solid #444;outline:none;}</style>
<script>
var want, gap = 0, opens = 0;
function call(q) { if (window.cef_to_byond) cef_to_byond("byond://" + q); else location.href = "byond://" + q; }
function visible() { call("winset?id=tgw&is-visible=true"); }
function gotpos(v) {
	call("winset?id=tgw&size=" + want);
	call("winset?id=tgw&pos=20,20");
	if (gap > 0)
		setTimeout(visible, gap);
	else
		visible();
}
function open(arg) {
	var p = arg.split(";");
	want = p\[0\];
	gap = +(p\[1\] || 0);
	document.getElementById("w").innerHTML = "<div class=bar>Title " + (++opens) + "</div><div>Are you sure about this?</div>" +
		"<span class=btn>Yes</span><span class=btn>No</span><span class=btn>Maybe</span><input id=i>";
	document.getElementById("i").focus();
	call("winset?id=tgw&is-visible=false");
	setTimeout(function() { call("winget?id=tgw&property=pos&callback=gotpos"); }, 0);
}
// tgui keeps its layout and redraws a small part at a resize
window.addEventListener("resize", function() { document.title = innerWidth + "x" + innerHeight; var b = document.querySelector(".bar"); if (b) b.textContent = "Title " + opens + " " + innerWidth; });
function suspend() {
	document.getElementById("w").innerHTML = "";
	call("winset?id=tgw&is-visible=false");
}
</script></head><body><div class=win id=w></div></body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(tgw_page, "window=tgw;can_minimize=0;auto_format=0;titlebar=0;can_resize=0;size=325x331")
	spawn(5)
		src << output("325x331", "tgw.browser:open")

/mob/verb/cycle(size as text, gap as num)
	src << output("[size];[gap]", "tgw.browser:open")

/mob/verb/cycles(n as num)
	for(var/i in 1 to n)
		src << output("", "tgw.browser:suspend")
		sleep(1)
		src << output("[i % 2 ? "400x120" : "325x331"];[(i % 4) * 10]", "tgw.browser:open")
		sleep(4)

/mob/verb/suspend()
	src << output("", "tgw.browser:suspend")
