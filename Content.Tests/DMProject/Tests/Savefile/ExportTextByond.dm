// ExportText() as BYOND 516 writes it (byond/exportform.txt): a list run of more than 10 keys has each key on its own
// line (tabs: 1 for the exported directory's own value, depth + 2 for a subdirectory), and object("",N) is the byte
// offset of the list in BYOND's binary data.
#ifndef BSAV_DIR
#define BSAV_DIR "byond/"
#endif

/proc/RunTest()
	var/savefile/S = new()
	var/list/L = list()
	for(var/i in 1 to 12)
		L += i
	S << L
	S["a/b"] << L
	S["a/b/c"] << list(L, L, list(L))
	var/list/Q = list(1)
	S["a/q"] << list(Q, list(Q, 2), Q)
	var/got = S.ExportText("/") + "####" + S.ExportText("/a") + "####" + S.ExportText("/a/b")
	var/want = replacetext(file2text(BSAV_DIR + "exportform.txt"), ascii2text(13), "")
	if(got != want)
		CRASH("ExportText differs:\n[got]\n--- BYOND:\n[want]")
