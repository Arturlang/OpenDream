// T24: windows that open take the keys, as BYOND. "vv" is TGMC's View Variables: a browse() popup with a title bar
// whose page focuses its search box on load, and <select> menus that open byond:// links on change.
// "tgin" is a TGUI text input: a popup with no title bar; the page focuses its text box from a timer, Enter sends
// the text and closes the window, then gives focus to the map. Results go to events_od.txt (events_by.txt).
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tile.dmi'
	icon_state = "a"

/mob
	icon = 'tile.dmi'
	icon_state = "me"

#ifdef OPENDREAM
#define EVENTS "events_od.txt"
#else
#define EVENTS "events_by.txt"
#endif

/proc/ev(t)
	text2file("[t]\n", EVENTS)

var/global/vv_page = {"<html><head><title>VV test</title><style>body{background:#304050}input{background:#8899aa}</style></head>
<body onload='var f=document.getElementById("filter");f.focus();f.select();'>
<select id='opts' onchange='location.href="byond://?pick="+this.value;this.selectedIndex=0;'>
<option value=''>Select option</option><option value='one'>One</option><option value='two'>Two</option>
<option value='three'>Three</option></select>
<input type='text' id='filter' style='width:100%'>
<textarea id='ta' style='background:#8899aa'></textarea>
<script>document.getElementById("filter").onkeydown=function(e){if(e.key=="Enter")location.href="byond://?vvtext="+encodeURIComponent(this.value);};
window.kp=new Array();document.addEventListener("keypress",function(e){window.kp.push(e.keyCode);});</script>
</body></html>"}

var/global/tgin_page = {"<html><head><style>html,body{margin:0;background:#202020;color:#fff}</style></head><body>
<textarea id='t'></textarea>
<script>
function call(q) { location.href = "byond://" + q; }
window.addEventListener("DOMContentLoaded", function() {
	call("winset?id=tgin&is-visible=true");
	setTimeout(function() { document.getElementById("t").focus(); }, 1);
});
document.getElementById("t").onkeydown = function(e) {
	if (e.key == "Enter") {
		e.preventDefault();
		call("?tgtext=" + encodeURIComponent(this.value));
		call("winset?id=tgin&is-visible=false");
		call("winset?id=map&focus=true");
	}
};
</script></body></html>"}

/mob/Login()
	..()
	loc = locate(4, 4, 1)

/mob/verb/vv()
	set name = "vv"
	src << browse(vv_page, "window=vv;size=475x300")

/mob/verb/tgin()
	set name = "tgin"
	src << browse(tgin_page, "window=tgin;titlebar=0;can_resize=0;can_minimize=0;size=325x130")

/mob/verb/stepped()
	set name = "stepped"
	set hidden = TRUE
	ev("moved north")

/client/Topic(href, list/href_list)
	if(href_list["pick"])
		ev("pick [href_list["pick"]]")
	else if(href_list["vvtext"])
		ev("vvtext [href_list["vvtext"]]")
	else if(href_list["tgtext"])
		ev("tgtext [href_list["tgtext"]]")
	else
		..()

