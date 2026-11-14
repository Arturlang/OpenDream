// BYOND names the mob it makes for a new player after the key. OD kept the type's name.
// Log: events_<engine>.txt. The key differs per engine; lines say "key" where the name equals it.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	mob = /mob/named

/world/New()
	..()
	fdel("events_[ENGINE].txt")

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/show(mob/M)
	var/client/C = M.client
	var/n = M.name
	if(C && n == C.key)
		n = "key"
	return "name=[n] real_name_is_key=[C && M:real_name == C.key] gender=[M.gender] client_gender_same=[C && M.gender == C.gender] key_set=[!!M.key]"

/mob/named
	name = "Bob"
	icon = 'tiles.dmi'
	icon_state = "white"
	var/real_name

/mob/named/New()
	note("New: name=[name] key=[key] client=[!!client] gender=[gender]")
	..()

/mob/named/Login()
	note("Login: [show(src)]")
	..()
	spawn(5)
		note("later: [show(src)]")
		// A second mob made by the game itself is not renamed
		var/mob/named/other = new
		note("game-made mob: name=[other.name]")
