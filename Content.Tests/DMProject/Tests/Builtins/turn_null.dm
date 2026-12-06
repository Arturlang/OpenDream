// turn() of null gives null, of text gives "bad turn" (BYOND 516.1686).
// Goonstation /mob/living/OnMove does turn(last_move_dir, 180) while last_move_dir is still null.

/proc/RunTest()
	ASSERT(isnull(turn(null, 180)))
	ASSERT(isnull(turn(null, 90)))
	ASSERT(isnull(turn(null, 0)))
	var/err
	try
		turn("abc", 180)
	catch(var/exception/e)
		err = e.name
	ASSERT(err == "bad turn")
