// MISC-27: output to a datum, obj, number or text does nothing on BYOND 516 (no runtime).
// TGMC does SEND_SOUND(src, ...) with src an admin verb datum (fun_verbs.dm:181).
/datum/output_thing
/obj/output_obj

/proc/RunTest()
	var/datum/output_thing/d = new
	var/obj/output_obj/o = new
	var/out = ""
	d << sound("a.ogg")
	out += "1;"
	d << "text"
	out += "2;"
	o << sound("a.ogg")
	out += "3;"
	o << "text"
	out += "4;"
	var/list/L = list(d, o)
	L << sound("a.ogg")
	out += "5;"
	d << browse("x", "window=w")
	out += "6;"
	d << image(null)
	out += "7;"
	var/n = 5
	n << "text"
	out += "8;"
	var/s = "str"
	s << "text"
	out += "9;"
	s << sound("a.ogg")
	out += "10;"
	d << output("x", "c")
	out += "11;"
	d << link("http://x")
	out += "12;"
	d << ftp("file.txt")
	out += "13;"
	L << browse("x", "window=w")
	out += "14;"
	o << browse("x", "window=w")
	out += "15;"
	o << output("x", "c")
	out += "16;"
	ASSERT(out == "1;2;3;4;5;6;7;8;9;10;11;12;13;14;15;16;")
