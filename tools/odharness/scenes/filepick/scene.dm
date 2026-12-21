// tg chat settings import and export (tgui-panel SettingsGeneral). The page in "pagebrowser":
//   Import (0,0 to 256,100): a hidden <input type=file> clicked from the button, read by FileReader as tgui-core's
//   Button.File does ("probe:import TEXT");
//   Export (0,120 to 256,220): showSaveFilePicker(), then createWritable().write() ("probe:export done" or
//   "probe:export error NAME").

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

var/global/test_page = {"<html><head><style>
body { margin: 0; background: #224; color: #fff; }
button { display: block; width: 256px; height: 100px; margin: 0 0 20px 0; }
</style><script>
function rep(t) { (new Image()).src = "byond://odlog?text=" + encodeURIComponent("probe:" + t); }
function pick() { document.getElementById("f").click(); }
function picked(e) {
	var files = e.target.files;
	if (!files || !files.length) { rep("import none"); return; }
	var r = new FileReader();
	r.onload = function() { rep("import " + r.result); };
	r.readAsText(files\[0]);
}
function save() {
	if (!window.showSaveFilePicker) { rep("export error nopicker"); return; }
	window.showSaveFilePicker({suggestedName: "chat.json", types: \[{description: "SS13 file", accept: {"application/json": \[".json"]}}]})
		.then(function(h) { return h.createWritable(); })
		.then(function(w) { return w.write("exported-ok").then(function() { return w.close(); }); })
		.then(function() { rep("export done"); })
		.catch(function(e) { rep("export error " + e.name); });
}
window.addEventListener("load", function() { rep("ready"); });
</script></head><body>
<button id="imp" onclick="pick()">Import settings</button>
<input id="f" type="file" accept=".json" hidden onchange="picked(event)">
<button id="exp" onclick="save()">Export settings</button>
</body></html>"}

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	src << browse(test_page, "window=pagebrowser")
