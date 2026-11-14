// trimtext() (BYOND 516) on each kind of whitespace and on values that are not text. OD already matched.
/proc/show(t)
	return isnull(t) ? "null" : "\[[replacetext(replacetext(t, "\n", "\n"), "\t", "\t")]\]"

/proc/regress_run()
	var/list/inputs = list("  abc  ", "abc", "", "   ", "\tab c\n", " \n x \t ", "a  b")
	for(var/i in 1 to length(inputs))
		regress_log("trim [i]", show(trimtext(inputs[i])))
	regress_log("trim null", show(trimtext(null)))
	regress_log("trim num", show(trimtext(5)))
