// As code/modules: verbs declared after world.dm
/mob/living/proc/__gvb_whisper_verb(list/structured_args)
	var/static/reg_message = register_verb_arg("/mob/living whisper_verb (late file) [__TYPE__]", "message")

/client/proc/__gvb_ooc(list/structured_args)
	var/static/reg_msg = register_verb_arg("/client ooc (late file) [__PROC__]", "msg")

/client/proc/plain()
	var/static/reg_msg = register_verb_arg("/client plain (late file)", "msg")
