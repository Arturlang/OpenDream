// A change of body, as an admin does in TGMC (ctrl-click to spawn in as a mob, or aghost and back): the new body has
// 16 overlays, each from an icon file the client has not loaded this session (o01.dmi .. o16.dmi, about 400 KB each,
// made by mkicons.py), and its own HUD of 450 screen objects, set on Login as TGMC does (client.screen = list(),
// then the HUD; one object twice), and a status image over it. BYOND draws the body whole and the new HUD in the
// frame the view switches, and the body glides from its first step.
// OD drew the overlays one by one as their files came, the body not at all for some frames (its look came a tick
// after its state), and the HUD over several frames (one network message per screen object).
// The client case writes go.txt; the scene then makes the body 1 tile east, moves the client into it, and a tick
// later the body walks east and back, 2 tiles each way, one step each 4 ticks with glide_size 8.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

#define HUD_SIZE 450

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/hud
	icon = 'arrow.dmi'
	icon_state = "dot"
	layer = 20
	plane = 10

// Each HUD has its plane master and a relay of it, as TGMC's
/obj/hud/master
	screen_loc = "CENTER"
	appearance_flags = PLANE_MASTER
	render_target = "*hud"

/obj/hud/relay
	screen_loc = "1,1"
	plane = 20
	render_source = "*hud"

/mob
	icon = 'arrow.dmi'
	icon_state = "dot"
	var/list/hud = list()

/mob/New()
	..()
	for(var/i in 1 to HUD_SIZE)
		var/obj/hud/H = new
		H.screen_loc = "1:[i % 32],1:[round(i / 32)]"
		hud += H
	hud += new /obj/hud/master
	hud += new /obj/hud/relay

/mob/body
	name = "body"
	icon_state = "arrow"
	glide_size = 8

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/mob/body/New()
	..()
	// Its HUD's icon comes from a file of the body: with a cold cache the new HUD waits for it
	for(var/obj/hud/H as anything in hud)
		H.icon = 'o16.dmi'
		H.icon_state = "noise1"
	var/list/files = list('o01.dmi', 'o02.dmi', 'o03.dmi', 'o04.dmi', 'o05.dmi', 'o06.dmi', 'o07.dmi', 'o08.dmi',
		'o09.dmi', 'o10.dmi', 'o11.dmi', 'o12.dmi', 'o13.dmi', 'o14.dmi', 'o15.dmi', 'o16.dmi')
	var/n = 0
	for(var/file in files)
		n++
		overlays += image(file, "s[n < 10 ? "0" : ""][n]")

/mob/Login()
	..()
	client.screen = list()
	client.screen += hud
	client.screen += hud[1]
	if(istype(src, /mob/body))
		// A status image over the body, its look set after it was made (TGMC's health HUD icons)
		var/image/status = image('arrow.dmi', src, "dot", 25)
		status.icon_state = "arrow"
		client.images += status
		spawn(world.tick_lag)
			// As a held key moves it; client.Move() gives what mob.Move() gave (OD gave null)
			var/list/moves = list()
			for(var/d in list(EAST, EAST, WEST, WEST))
				moves += "[client?.Move(get_step(src, d), d)]"
				sleep(world.tick_lag * 4)
			note("moves [jointext(moves, ",")]")
		return
	loc = locate(3, 4, 1)
	fdel("events_[ENGINE].txt")
	note("login")
	spawn(5)
		while(client)
			if(fexists("go.txt"))
				fdel("go.txt")
				var/mob/body/B = new(locate(4, 4, 1))
				B.key = key
				// The old HUD is deleted in the same tick, as TGMC deletes the ghost of a spatial agent
				for(var/obj/hud/H as anything in hud)
					del(H)
				note("swap")
				return
			if(fexists("agent.txt"))
				fdel("agent.txt")
				// TGMC's spatial agent (T30): a new body on the same tile, its icon made at runtime (TGMC builds each
				// human's body icon with Blend), gets the key; the old mob's HUD is deleted in the same tick, and the old
				// mob goes to nullspace (TGMC's qdel), then is deleted 2 s later.
				var/mob/body/B = new(loc)
				var/icon/I = icon('arrow.dmi', "arrow")
				I.Blend(rgb(rand(0, 255), rand(0, 255), rand(0, 255)), ICON_ADD)
				B.icon = I
				B.key = key
				for(var/obj/hud/H as anything in hud)
					del(H)
				note("agent")
				loc = null
				sleep(20)
				del(src)
			if(fexists("del.txt"))
				fdel("del.txt")
				// 50 HUD objects deleted, and no change of client.screen. BYOND takes them out of client.screen.
				// The eye goes to a new object in the same tick, so the client case sees the tick.
				for(var/i in 1 to 50)
					del(hud[i])
				var/obj/M = new(locate(6, 6, 1))
				M.icon = 'arrow.dmi'
				M.icon_state = "dot"
				client.eye = M
				note("del [client.screen.len]")
			sleep(1)

// T30: an icon made by DM code (TGMC makes each new body's icons so), big (about 400 KB), the same bytes each time.
// Each call makes it again: a new resource id with the same data.
/mob/verb/make_icon(n as num)
	var/icon/I = icon('o01.dmi')
	I.Blend(rgb(40, 80, 120), ICON_ADD)
	var/obj/O = new(locate(2 + n, 2, 1))
	O.name = "made[n]"
	O.icon = I
	O.icon_state = "s01"

// T30: TGMC's new body came in a tick with 95 animate() calls. A new obj with a new look (its colour from n) and 200
// animate() calls on HUD objects in the same tick.
/mob/verb/make_burst(n as num)
	for(var/i in 1 to 200)
		animate(hud[i], alpha = 254 - (n % 2), time = 1)
	var/obj/O = new(locate(2 + n, 3, 1))
	O.name = "burst[n]"
	O.icon = 'arrow.dmi'
	O.icon_state = "arrow"
	O.color = rgb(n * 7 % 256, 100, 200)

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
	fps = 60
