// A pooled TGUI window used for prompt after prompt (TGMC tour: tgui_alert, tgui_input_list, ...): each time the
// page hides, puts in new content, shows itself and sets a new size and pos. On OD the browser sometimes painted
// no frame at the new size for seconds; the popup showed after its 1 s wait with the old page frame stretched.
// Verb resizes: the same with only size changes (about 1 resize in 5 got no frame at its size, client case
// paintstall). Verb cycle: the whole prompt cycle (about 1 in 15 timed out).
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/stall_page = {"<html><head><style>html,body{margin:0;height:100%;background:#2266aa;color:#fff;font:14px sans-serif;}</style>
<script>
var wantSize;
function call(q) { location.href = "byond://" + q; }
function later(f) { setTimeout(f, 0); }
function gotpos(v) {
	call("winset?id=tgstall&size=" + wantSize);
	later(function() { call("winset?id=tgstall&pos=100,80"); });
}
function show(size) {
	wantSize = size;
	call("winset?id=tgstall&is-visible=true");
	later(function() { call("winget?id=tgstall&property=pos&callback=gotpos"); });
}
function suspend() {
	document.body.innerHTML = "";
	call("winset?id=tgstall&is-visible=false");
}
function next(arg) {
	var parts = arg.split(";");
	var size = parts.shift();
	var n = parseInt(parts.shift(), 10);
	var html = "<h3>Prompt " + n + "</h3>";
	for (var i = 0; i < (n % 7) + 1; i++)
		html += "<p>Line " + i + " of prompt " + n + "</p>";
	document.body.innerHTML = html;
	document.body.style.background = (n % 2) ? "#2266aa" : "#aa6622";
	show(size);
}
window.addEventListener("DOMContentLoaded", function() { show("325x330"); });
</script></head><body></body></html>"}

var/global/list/stall_sizes = list("1140x650", "400x120", "325x330", "325x135", "270x140", "500x600")

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(stall_page, "window=tgstall;can_minimize=0;auto_format=0;titlebar=0;can_resize=0;")

// resizes N: the shown popup takes the next size N times, its page the same
/mob/verb/resizes(n as num)
	set waitfor = FALSE
	for(var/i in 1 to n)
		winset(src, "tgstall", "size=[stall_sizes[(i % length(stall_sizes)) + 1]]")
		sleep(3)

// cycle N: N prompts, each with the next size
/mob/verb/cycle(n as num)
	set waitfor = FALSE
	for(var/i in 1 to n)
		src << output("", "tgstall.browser:suspend")
		sleep(2)
		src << output("[stall_sizes[(i % length(stall_sizes)) + 1]];[i]", "tgstall.browser:next")
		sleep(12)
