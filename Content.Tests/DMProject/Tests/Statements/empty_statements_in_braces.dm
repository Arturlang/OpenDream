// A braced block on one line, then spaces and a comment, then "else" (BYOND 516.1686; Ratwood heap.dm: "else if(x) { ;; } // c")
/proc/sink(n)
	. = n * 2
	if(. > 10)
		. = 0
	else if(. + 1 > 5) { ;; } // no-op
	else
		. += 1

/proc/sink2(n)
	if(n > 10) { . = 1 }   // spaces only
	else if(n > 5) { . = 2 }
	else
		. = 3

/proc/RunTest()
	ASSERT(sink(1) == 3)
	ASSERT(sink(3) == 6)
	ASSERT(sink(9) == 0)
	ASSERT(sink2(11) == 1)
	ASSERT(sink2(6) == 2)
	ASSERT(sink2(1) == 3)
