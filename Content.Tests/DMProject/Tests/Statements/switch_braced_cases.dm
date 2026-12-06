// A switch case with its body in braces on one line, and a comment after it (BYOND 516.1686; Ratwood NeuFood.dm)
/datum/o
	var/px = 5
	var/py = 20

/proc/sw(step)
	var/datum/o/over = new
	switch(step)
		if(1) { over.px = -7; over.py = 7 }   // NW
		if(2) { over.px = 7;  over.py = 9 }   // NE
	return "[over.px],[over.py]"

/proc/RunTest()
	ASSERT(sw(1) == "-7,7")
	ASSERT(sw(2) == "7,9")
	ASSERT(sw(3) == "5,20")
