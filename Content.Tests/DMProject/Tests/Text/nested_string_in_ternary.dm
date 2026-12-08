// A string with embedded expressions inside a ternary inside an embedded expression (BYOND 516.1686; Ratwood bulk.dm)
/datum/fr
	var/file = "a.dm"
	var/line = 12
	var/name = "p"

/proc/RunTest()
	var/datum/fr/frame = new
	var/t = "[frame.name][frame.file ? " ([frame.file]:[frame.line])" : ""]"
	ASSERT(t == "p (a.dm:12)")
	frame.file = null
	t = "[frame.name][frame.file ? " ([frame.file]:[frame.line])" : ""]"
	ASSERT(t == "p")
