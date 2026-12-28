// Ctrl+V, Ctrl+C and Ctrl+X in a page, like in /tg/'s character creator.
// "t" is a textarea, "i" an input limited to 20 characters, "r" an input controlled by a script like in React, "w" a
// password box, "h" a box that handles the paste event itself, "n" a box that blocks Ctrl+V in keydown, "f" a frame with
// its own input and "p" plain text. evs lists the paste, copy, cut and input events.

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/paste_page = {"<html><body style='margin:4px;background:#333;color:#fff'>
<textarea id='t' style='width:200px;height:40px'></textarea>
<input id='i' maxlength='20'><input id='r'><br>
<input id='w' type='password'><input id='h'><input id='n'>
<p id='p'>plain page text</p>
<iframe id='f' style='width:200px;height:50px' srcdoc="<input id='x'>"></iframe>
<script>
var evs = \[], kept = '';
function el(id) { return id == 'x' ? document.getElementById('f').contentDocument.getElementById('x') : document.getElementById(id); }
function put(id, v) { var e = el(id); if (id == 'x') document.getElementById('f').contentWindow.focus(); e.focus(); e.value = v; if (id == 'r') kept = v; e.select(); evs = \[]; return id; }
function pick() { document.activeElement.blur(); getSelection().selectAllChildren(el('p')); evs = \[]; return String(getSelection()); }
\['paste', 'copy', 'cut', 'input'].forEach(function(k) {
	document.addEventListener(k, function(e) { evs.push(k == 'input' ? 'input' : k + (e.clipboardData ? '' : '!')); });
});
el('r').addEventListener('input', function() { kept = this.value; setTimeout(function() { el('r').value = kept; }, 0); });
el('h').addEventListener('paste', function(e) { e.preventDefault(); this.value = 'took ' + e.clipboardData.getData('text/plain'); });
el('h').addEventListener('copy', function(e) { e.preventDefault(); e.clipboardData.setData('text/plain', 'given'); });
el('n').addEventListener('keydown', function(e) { if (e.ctrlKey && e.keyCode == 86) e.preventDefault(); });
</script></body></html>"}

/world/New()
	..()
	fdel("events_od.txt")

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(paste_page, "window=pagebrowser")
	text2file("login\n", "events_od.txt")

/mob/verb/focuspage()
	set hidden = 1
	winset(src, "pagebrowser", "focus=true")
