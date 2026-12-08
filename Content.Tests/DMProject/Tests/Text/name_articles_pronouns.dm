// Articles for "[O]", \the, \a and the pronoun macros. Expected values are BYOND 516.1686 output.
/obj/nap

/proc/nap_show(obj/O, n)
	O.name = n
	return "[O]|\the [O]|\a [O]"

/proc/RunTest()
	var/obj/nap/O = new
	// Only a lowercase letter first gives an article
	ASSERT(nap_show(O, "x") == "The x|the x|a x")
	ASSERT(nap_show(O, "X") == "X|X|X")
	ASSERT(nap_show(O, "<b>x</b>") == "<b>x</b>|<b>x</b>|<b>x</b>")
	ASSERT(nap_show(O, "1x") == "1x|1x|1x")
	ASSERT(nap_show(O, "_x") == "_x|_x|_x")
	ASSERT(nap_show(O, "'x") == "'x|'x|'x")
	ASSERT(nap_show(O, "(x)") == "(x)|(x)|(x)")
	ASSERT(nap_show(O, "&amp;x") == "&amp;x|&amp;x|&amp;x")
	ASSERT(nap_show(O, "[ascii2text(201)]x") == "[ascii2text(201)]x|[ascii2text(201)]x|[ascii2text(201)]x")
	ASSERT(nap_show(O, "[ascii2text(233)]x") == "The [ascii2text(233)]x|the [ascii2text(233)]x|a [ascii2text(233)]x")
	ASSERT(nap_show(O, " x") == " x| x| x")
	ASSERT(nap_show(O, "\improper X") == "The X|the X|a X")
	ASSERT(nap_show(O, "\proper x") == "x|x|x")

	O.name = "thing"
	O.gender = MALE
	ASSERT("[O] \He \he \His \his \him \himself \hers" == "The thing He he His his him himself his")
	O.gender = FEMALE
	ASSERT("[O] \He \he \His \his \him \himself \hers" == "The thing She she Her her her herself hers")
	O.gender = NEUTER
	ASSERT("[O] \He \he \His \his \him \himself \hers" == "The thing It it Its its it itself its")
	O.gender = PLURAL
	ASSERT("[O] \He \he \His \his \him \himself \hers" == "The thing They they Their their them themselves theirs")
