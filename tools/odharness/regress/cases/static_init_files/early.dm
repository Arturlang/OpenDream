// As code/controllers/globals.dm and code/datums/verb_metadata.dm
var/global/datum/globals/GLOB

/datum/globals
	var/global/list/pending_verb_args

/datum/globals/New()
	GLOB = src
	pending_verb_args = list()
	note("GLOB made")

/proc/register_verb_arg(key, arg)
	try
		if(!GLOB.pending_verb_args[key])
			GLOB.pending_verb_args[key] = list()
		GLOB.pending_verb_args[key] += arg
		note("register [key]: ok")
	catch(var/exception/e)
		note("register [key]: failed")
	return TRUE

// As mob_say.dm: GAME_VERB(/mob, say_verb, ...) VERB_ARG(message, ...)
/mob/proc/__gvb_say_verb(list/structured_args)
	var/static/reg_message = register_verb_arg("/mob say_verb (early file) [__TYPE__] [__PROC__]", "message")

/datum/early
	var/static/type_static = note("type static (early file)")
	var/static/type_static_typed = note("type static with __TYPE__ (early file) [__TYPE__]")
