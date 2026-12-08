// BUBBER-5 (/tg/ and TGMC runechat): "\icon[x]" is text, as BYOND 516 writes it. The game puts it in maptext for the
// emote, radio and language icons. OD wrote a hidden code for atoms only (images and /icon gave nothing).

/proc/RunTest()
	var/image/I = image('transform_states.dmi', icon_state = "grad")
	var/t = "\icon[I]"
	var/regex/R = regex(@"^<IMG CLASS=icon SRC=\[0x[0-9a-f]+\] ICONSTATE='grad'>$")
	if(!R.Find(t))
		CRASH("image: [t]")
	if(t != "<IMG CLASS=icon SRC=\ref['transform_states.dmi'] ICONSTATE='grad'>")
		CRASH("image src is not the file's ref: [t]")
	if(length("a[t]b") != length(t) + 2)
		CRASH("length")

	var/obj/O = new
	O.icon = 'transform_states.dmi'
	O.icon_state = "grad"
	O.dir = WEST
	if("\icon[O]" != t)
		CRASH("obj: [ "\icon[O]" ]")
	O.icon_state = ""
	if("\icon[O]" != "<IMG CLASS=icon SRC=\ref['transform_states.dmi']>")
		CRASH("obj with no state: [ "\icon[O]" ]")

	var/mutable_appearance/M = new
	M.icon = 'transform_states.dmi'
	M.icon_state = "grad"
	if("\icon[M]" != t)
		CRASH("mutable_appearance: [ "\icon[M]" ]")

	var/icon/C = icon('transform_states.dmi', "grad")
	var/c = "\icon[C]"
	var/regex/RC = regex(@"^<IMG CLASS=icon SRC=\[0x[0-9a-f]+\]>$")
	if(!RC.Find(c) || c == "<IMG CLASS=icon SRC=\ref['transform_states.dmi']>")
		CRASH("icon: [c]")

	if("\icon['transform_states.dmi']" != "<IMG CLASS=icon SRC=\ref['transform_states.dmi']>")
		CRASH("file: [ "\icon['transform_states.dmi']" ]")
	if("\icon[null]" != "<IMG CLASS=icon SRC=\[0x0]>")
		CRASH("null: [ "\icon[null]" ]")
	if("\icon["abc"]" != "<IMG CLASS=icon SRC=\[0x0] ICONSTATE='abc'>")
		CRASH("text: [ "\icon["abc"]" ]")
	var/datum/D = new
	if("\icon[D]" != "<IMG CLASS=icon SRC=\[0x0]>")
		CRASH("datum: [ "\icon[D]" ]")
