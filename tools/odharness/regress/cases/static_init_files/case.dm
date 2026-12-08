// /tg/ (G11 say, G9 point, examine): tgstation.dme includes code/genesis_call.dme first. Its /world/proc/_()
// has var/static/_ = world.Genesis(); Genesis() (in a later file) makes GLOB. Verbs made with GAME_VERB keep
// their arguments in proc statics (VERB_ARG: var/static/x = ____register_verb_arg(...)) that add to a GLOB
// list. With no registered arguments say() gets no message and nothing is said.
#include "early.dm"
#include "world_genesis.dm"
#include "late.dm"

/proc/note(what)
	text2file("[what]\n", "order.txt")
	return what

/proc/regress_run()
	var/i = 0
	for(var/what in splittext(file2text("order.txt"), "\n"))
		if(what)
			regress_log("[++i]", what)
	fdel("order.txt")
	for(var/key in GLOB.pending_verb_args)
		regress_log("registered", key)
