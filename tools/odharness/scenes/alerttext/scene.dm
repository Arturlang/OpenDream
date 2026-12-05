// alert() windows with messages of other lengths, one per run (-D ONLY_A2 etc.; none: all), titles A1 to A7 (A7 an input()). TGMC's VV edit asks
// "Editing this var may break things. Are you sure you want to continue?" (A2): OD's window was narrower than the
// one line of text, so both ends were cut off. Window size and control places come from odh.py tree / the prompt hook.
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tile.dmi'
	icon_state = "a"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
#if !defined(ONLY_A1) && !defined(ONLY_A2) && !defined(ONLY_A3) && !defined(ONLY_A4) && !defined(ONLY_A5) && !defined(ONLY_A6) && !defined(ONLY_A7) || defined(ONLY_A1)
	spawn(5)
		alert(src, "Short", "A1", "Yes", "No")
#endif
#if !defined(ONLY_A1) && !defined(ONLY_A2) && !defined(ONLY_A3) && !defined(ONLY_A4) && !defined(ONLY_A5) && !defined(ONLY_A6) && !defined(ONLY_A7) || defined(ONLY_A2)
	spawn(6)
		alert(src, "Editing this var may break things. Are you sure you want to continue?", "A2", "Yes", "No")
#endif
#if !defined(ONLY_A1) && !defined(ONLY_A2) && !defined(ONLY_A3) && !defined(ONLY_A4) && !defined(ONLY_A5) && !defined(ONLY_A6) && !defined(ONLY_A7) || defined(ONLY_A3)
	spawn(7)
		alert(src, "This is a very long message for an alert box. It goes on and on, with many words in it, so that it must wrap to more than one line on any engine. And then it goes on a bit more, to be sure it is long.", "A3", "Yes", "No")
#endif
#if !defined(ONLY_A1) && !defined(ONLY_A2) && !defined(ONLY_A3) && !defined(ONLY_A4) && !defined(ONLY_A5) && !defined(ONLY_A6) && !defined(ONLY_A7) || defined(ONLY_A4)
	spawn(8)
		alert(src, "First line\nSecond line, a little longer\nThird", "A4", "OK")
#endif
#if !defined(ONLY_A1) && !defined(ONLY_A2) && !defined(ONLY_A3) && !defined(ONLY_A4) && !defined(ONLY_A5) && !defined(ONLY_A6) && !defined(ONLY_A7) || defined(ONLY_A5)
	spawn(9)
		alert(src, "Variable appears to be NUMBER. Are you sure you want to edit it?", "A5", "Yes", "No", "Cancel")
#endif
#if !defined(ONLY_A1) && !defined(ONLY_A2) && !defined(ONLY_A3) && !defined(ONLY_A4) && !defined(ONLY_A5) && !defined(ONLY_A6) && !defined(ONLY_A7) || defined(ONLY_A6)
	spawn(10)
		alert(src, "This is a very long message for an alert box. It goes on and on, with many words in it, so that it must wrap to more than one line on any engine. And then it goes on a bit more, to be sure it is long. This is a very long message for an alert box. It goes on and on, with many words in it, so that it must wrap to more than one line on any engine. And then it goes on a bit more, to be sure it is long. This is a very long message for an alert box. It goes on and on, with many words in it, so that it must wrap to more than one line on any engine. And then it goes on a bit more, to be sure it is long.", "A6", "OK")
#endif
#if !defined(ONLY_A1) && !defined(ONLY_A2) && !defined(ONLY_A3) && !defined(ONLY_A4) && !defined(ONLY_A5) && !defined(ONLY_A6) && !defined(ONLY_A7) || defined(ONLY_A7)
	spawn(11)
		input(src, "This is a very long message for an alert box. It goes on and on, with many words in it, so that it must wrap to more than one line on any engine. And then it goes on a bit more, to be sure it is long.", "A7") as text|null
#endif
