// TG-6: /tg/'s old admin Player Panel (code/modules/admin/player_panel.dm player_panel_new) is raw HTML through
// browse() with no text colour: the browser default (black on white). The test reads computed colours.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	var/dat = "<html><head><meta http-equiv='X-UA-Compatible' content='IE=edge' charset='UTF-8'/><title>Player Panel</title></head>"
	dat += {"
		<head>
			<script type='text/javascript'>
				function updateSearch(){}
				function selectTextField(){ document.getElementById('filter').focus(); }
			</script>
		</head>
	"}
	dat += "<body onload='selectTextField(); updateSearch();' onkeyup='updateSearch();'>"
	dat += {"
		<table width='560' align='center' cellspacing='0' cellpadding='5' id='maintable'>
			<tr id='title_tr'>
				<td align='center' id='title'>
					<font size='5'><b>Player panel</b></font><br>
					Hover over a line to see more information - <a href='byond://?check_antagonist=1'>Check antagonists</a>
					<p>
				</td>
			</tr>
			<tr id='search_tr'>
				<td align='center'>
					<b>Search:</b> <input type='text' id='filter' value='' style='width:300px;'>
				</td>
			</tr>
		</table>
		<table width='560' align='center' cellspacing='0' cellpadding='5' id='maintable_data'>
			<tr id='data1'><td align='center' bgcolor='#e6e6e6' id='cell1'><a id='link1'><b id='search1'>Name - Real - key (Job)</b></a></td></tr>
		</table>
	</body></html>
	"}
	src << browse(dat, "window=players;size=300x200")
	// Bubberstation's Show Player Panel (code/modules/admin/verbs/admingame.dm, BUBBER EDIT): the page asks for
	// color-scheme "light dark", so with a dark OS theme it is a dark page with light text
	var/body = "<html><head><meta name='color-scheme' content='light dark'><meta http-equiv='Content-Type' content='text/html; charset=UTF-8'><title>Options for key</title></head>"
	body += "<body>Options panel for <b id='who'>Name</b>"
	body += "<style>.mute-disabled { color: light-dark(blue, lightblue) } .mute-enabled { color: red }</style>"
	body += "<br>\[<A href='byond://?x=1'>Heal</A>\]<br><b>Mute:</b> <A class='mute-disabled' href='byond://?x=2'>IC</A>"
	body += "<br>Some more plain text so the page has text pixels to count.</body></html>"
	src << browse(body, "window=opts;size=300x200")

// TG-34: /tg/'s Game Panel, a /datum/browser page (code/datums/browser.dm): common.css (html/browser/common.css,
// here its main rules) by browse_rsc, page #272727, title strip #383838. A verb: it opens over the other two.
/mob/verb/gamepanel()
	src << browse_rsc('tgcommon.css', "tgcommon.css")
	var/game = {"<!DOCTYPE HTML PUBLIC "-//W3C//DTD HTML 4.01 Transitional//EN" "http://www.w3.org/TR/html4/loose.dtd">
<html><head><meta http-equiv='Content-Type' content='text/html; charset=UTF-8'><meta http-equiv='X-UA-Compatible' content='IE=edge'>
<link rel='stylesheet' type='text/css' href='tgcommon.css'></head>
<body scroll=auto><div class='uiWrapper'><div class='uiTitleWrapper'><div class='uiTitle'><tt>Game Panel</tt></div></div>
<div class='uiContent'><a href='byond://?x=3'>Dynamic Panel</a><BR><hr/><a href='byond://?x=4'>Spawn Panel</a><br>
</div></div></body></html>"}
	src << browse(game, "window=admin2;size=240x280")
