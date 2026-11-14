// TGMC set_macros() and erase_all_macros() (code/modules/keybindings/setup.dm) and SSinput.macro_set, copied.
// Key releases were lost in OD: keys_held kept every key, opposite keys cancelled, and the mob stopped.
// Log: events_<engine>.txt, one line per keyDown/keyUp and the macro state after setup.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif
#define REF(thing) (thing && istype(thing, /datum) && (thing:datum_flags & DF_USE_TAG) && thing:tag ? "[thing:tag]" : "\ref[thing]")
#define DF_USE_TAG (1<<4)

/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	turf = /turf/floor
	mob = /mob/walker

/datum/var/datum_flags = 0

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "white"

var/list/macro_set = list(
	"Any" = "\"KeyDown \[\[*\]\] \[\[map.mouse-pos\]\] \[\[map.size\]\]\"",
	"Any+UP" = "\"KeyUp \[\[*\]\] \[\[map.mouse-pos\]\] \[\[map.size\]\]\"",
	"Back" = "\".winset \\\"input.text=\\\"\\\"\\\"\"",
	"Tab" = "\".winset \\\"input.focus=true?map.focus=true:input.focus=true\\\"\"",
	"Escape" = "Reset-Held-Keys",
)

/client
	var/list/keys_held = list()

/client/proc/erase_all_macros()
	var/erase_output = ""
	var/list/macros = params2list(winget(src, "default.*", "command"))
	for(var/k in 1 to length(macros))
		var/list/split_name = splittext(macros[k], ".")
		var/macro_name = "[split_name[1]].[split_name[2]]"
		erase_output = "[erase_output];[macro_name].parent=null"
	note("erase: [erase_output]")
	winset(src, null, erase_output)

/client/proc/set_macros()
	set waitfor = FALSE
	erase_all_macros()
	for(var/k in 1 to length(macro_set))
		var/key = macro_set[k]
		var/command = macro_set[key]
		note("winset default-[REF(key)] name=[key]")
		winset(src, "default-[REF(key)]", "parent=default;name=[key];command=[command]")
	winset(src, null, "map.focus=true")
	note("macros now: [winget(src, "default.*", "command")]")

/client/verb/keyDown(_key as text, mousepos_x as num, mousepos_y as num, sizex as num, sizey as num)
	set instant = TRUE
	set hidden = TRUE
	keys_held[_key] = world.time
	note("down [_key] [mousepos_x],[mousepos_y] [sizex]x[sizey] held=[json_encode(keys_held)]")

/client/verb/keyUp(_key as text, mousepos_x as num, mousepos_y as num, sizex as num, sizey as num)
	set instant = TRUE
	set hidden = TRUE
	if(!keys_held[_key])
		note("up [_key] not held")
		return
	keys_held -= _key
	note("up [_key] held=[json_encode(keys_held)]")

/client/verb/reset_held_keys()
	set name = "Reset Held Keys"
	set hidden = TRUE
	for(var/key in keys_held)
		keyUp(key)

/mob/walker/Login()
	..()
	fdel("events_[ENGINE].txt")
	loc = locate(8, 8, 1)
	client.set_macros()
