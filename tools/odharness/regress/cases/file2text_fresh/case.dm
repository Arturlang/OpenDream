// file2text() reads the file as it is on disk now. OD kept the first content it read, so a file that another
// program changed (here: cmd, through shell()) read as before. The TGMC tour polls a file its runner writes.
/proc/regress_run()
	fdel("fresh.txt")
	text2file("one", "fresh.txt")
	regress_log("first", file2text("fresh.txt"))
	shell("cmd /c echo two> fresh.txt")
	regress_log("after another program wrote it", file2text("fresh.txt"))
	fdel("fresh.txt")
	regress_log("after fdel", isnull(file2text("fresh.txt")) ? "null" : "text")
