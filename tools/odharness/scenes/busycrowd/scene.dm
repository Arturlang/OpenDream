// TG-17: a crowd of /tg/-like humans on fire and bonfires (frame dips in a busy /tg/ room).
// Human: KEEP_TOGETHER, 24 overlays on float layers (added out of layer order, as /tg/ does), a KEEP_APART overlay on
// another plane (emissive blocker). On fire: a KEEP_APART fire overlay and a big BLEND_ADD light underlay; each burn
// tick (0.2 s, /tg/ fire_stacks) the fire overlay and the light underlay are taken off and put on again
// (update_overlays and the light's hide/show). 15 objs in each human's contents. Bonfire: /tg/'s /particles/bonfire.
// Verbs: crowd N, burn N, bonfire N, cfps N. -D AUTO: 60 humans, all burning, 6 bonfires, client.fps 100.
/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = null

/mob/Login()
	..()
	loc = locate(8, 8, 1)
#ifdef AUTO
	client.fps = 100
	spawn(10)
		crowd(60)
		burn(60)
		bonfire(6)
		chat(20)
#endif

var/list/humans = list()
var/list/fires = list()
var/chatting = 0

// /tg/ runechat: a maptext image over the speaker in client.images, fades in, rises, goes after a time
/mob/verb/chat(n as num)
	chatting = n
	spawn()
		while(chatting)
			var/i = 0
			for(var/mob/human/H in humans)
				if(i++ >= chatting)
					break
				var/image/I = image(loc = H, layer = 100)
				I.plane = 20
				I.appearance_flags = KEEP_APART | RESET_COLOR | RESET_ALPHA | RESET_TRANSFORM
				I.maptext_width = 96
				I.maptext_height = 48
				I.maptext_x = -32
				I.pixel_y = 24
				I.maptext = "<span style='text-align:center;color:#ffd0a0;-dm-text-outline:1px black'>[pick("screams!", "AAAAH!", "Help, I'm on fire!")]</span>"
				I.alpha = 0
				if(client)
					client.images += I
				animate(I, alpha = 255, pixel_y = 30, time = 3)
				spawn(25)
					if(client)
						client.images -= I
			sleep(10)

/mob/verb/crowd(n as num)
	for(var/mob/human/H in humans)
		del(H)
	humans.Cut()
	var/i = 0
	for(var/y in 2 to 14)
		for(var/x in 2 to 14)
			if(i >= n)
				return
			if(x == 8 && y == 8)
				continue
			if((x + y * 3) % 7 == 0)
				continue
			humans += new /mob/human(locate(x, y, 1), i)
			i++

/mob/verb/burn(n as num)
	var/i = 0
	for(var/mob/human/H in humans)
		H.burning = i < n
		i++

/mob/verb/bonfire(n as num)
	for(var/obj/bonfire/B in fires)
		del(B)
	fires.Cut()
	for(var/i in 1 to n)
		fires += new /obj/bonfire(locate(3 + (i * 5) % 11, 3 + (i * 3) % 10, 1))

// PERF-16: translucent humans (a group's alpha is a shader parameter: each draw of a group needs its own values)
/mob/verb/tint(n as num)
	var/i = 0
	for(var/mob/human/H in humans)
		H.alpha = n ? 180 + (i % 3) * 20 : 255
		i++

// An overlay in each human's group: each group texture must be drawn again
/mob/verb/dress()
	for(var/mob/human/H in humans)
		H.overlays += image('body.dmi', icon_state = "p5", layer = -0.5)

// Each eyelid (a render target read in each group) gets another icon: each group texture must be drawn again
/mob/verb/eyes()
	for(var/mob/human/H in humans)
		H.E.icon_state = "p6"

/mob/verb/cfps(n as num)
	usr.client.fps = n

// PERF-16: the eye walks 3 tiles east and back (n = 1) or stands (n = 0): frames with a moving view
/mob/var/pacing = 0
/mob/verb/eyewalk(n as num)
	pacing = n
	density = 0
	spawn()
		var/d = EAST
		var/k = 0
		while(pacing)
			step(src, d)
			if(++k == 3)
				k = 0
				d = turn(d, 180)
			sleep(2)

/mob/human
	appearance_flags = KEEP_TOGETHER | TILE_BOUND | PIXEL_SCALE | LONG_GLIDE
	layer = 4
	var/burning = FALSE
	var/stacks = 0
	var/image/fire
	var/image/light
	var/obj/eyelid/E

/mob/human/New(loc, seed)
	..()
	// Added out of layer order: /tg/ dresses a body part by part
	for(var/k in 0 to 23)
		var/image/I = image('body.dmi', icon_state = "p[(k + seed) % 8]", layer = -1 - ((k * 7 + seed) % 24))
		I.pixel_y = (k % 6) - 3
		I.pixel_x = (k % 4) - 2
		overlays += I
	// Worn and carried items: /tg/ outfits put 15-25 objects in a human's contents
	for(var/k in 1 to 15)
		new /obj/item(src)
	var/image/B = image('body.dmi', icon_state = "p0")
	B.plane = 5
	B.appearance_flags = KEEP_APART | RESET_COLOR
	B.alpha = 40
	overlays += B
	// /tg/ eyes: an eyelid obj in vis_contents draws into a "*" render target, an overlay in the group shows it. The
	// eyelid blinks by a looping animate() (an animated look each frame).
	E = new
	E.render_target = "*eyelid[seed]"
	vis_contents += E
	var/image/L = image(null, layer = -0.25)
	L.render_source = "*eyelid[seed]"
	overlays += L
	animate(E, alpha = 0, time = 0, loop = -1)
	animate(time = 200 + seed % 10 * 5)
	animate(alpha = 255, time = 0)
	animate(time = 2)
	spawn(seed % 4)
		burn_loop()

/obj/eyelid
	icon = 'body.dmi'
	icon_state = "p1"
	alpha = 0

/mob/human/proc/burn_loop()
	while(src)
		sleep(2)
		if(!burning)
			if(fire)
				overlays -= fire
				underlays -= light
				fire = null
				light = null
			continue
		stacks = (stacks + 1) % 20
		if(fire)
			overlays -= fire
		fire = image('fire.dmi', icon_state = stacks < 10 ? "small" : "big", layer = -30)
		fire.appearance_flags = KEEP_APART | RESET_COLOR
		overlays += fire
		// The light: hide, change, show (two changes of the holder's look per light var)
		if(light)
			underlays -= light
		light = image('light.dmi', icon_state = "light")
		light.plane = 10
		light.blend_mode = BLEND_ADD
		light.pixel_x = -32
		light.pixel_y = -32
		light.alpha = 120 + stacks * 6
		light.appearance_flags = RESET_COLOR | RESET_ALPHA | RESET_TRANSFORM | KEEP_APART
		underlays += light

/obj/item
	icon = 'body.dmi'
	icon_state = "p3"

/particles/bonfire
	icon = 'spark.dmi'
	icon_state = "spark"
	width = 100
	height = 100
	count = 1000
	spawning = 4
	lifespan = 7
	fade = 10
	grow = -0.01
	velocity = list(0, 0)
	position = generator("circle", 0, 16, NORMAL_RAND)
	drift = generator("vector", list(0, -0.2), list(0, 0.2))
	gravity = list(0, 0.95)
	scale = generator("vector", list(0.3, 0.3), list(1, 1), NORMAL_RAND)
	rotation = 30
	spin = generator("num", -20, 20)

/obj/bonfire
	icon = 'fire.dmi'
	icon_state = "big"
	layer = 3

/obj/bonfire/New()
	..()
	particles = new /particles/bonfire
