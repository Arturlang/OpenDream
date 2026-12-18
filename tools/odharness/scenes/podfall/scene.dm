// ICON-36: /tg/'s supply pod (code/modules/cargo/supplypod.dm), its creation and fall as the express console sends it
// ("sometimes supply pods don't render their icons"). The pod: KEEP_TOGETHER, made in nullspace, set_style() and
// update_appearance() there (overlays: a door icon masked at run time by Blend/MapColors/SwapColor, and a decal),
// then begin_launch(): a glow obj in vis_contents, update_appearance() again, forceMove() to the landing turf,
// pixel_x/pixel_z on a circle, a turn transform, FLY_LAYER and a higher plane, animate() down over 4 ds; at the
// end plane and layer back, and opened: the overlays again (a masked decal). Colours: pod magenta, door cyan.
// Verb pods N: N pods, one each 3 ds, on tiles round the middle; each logs "POD landed X Y".
#define POD_PLANE 5

/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/player
	icon = null

/mob/player/Login()
	..()
	loc = locate(8, 8, 1)
	world.log << "PODFALL ready"

/obj/effect/engineglow
	icon = 'pods.dmi'
	icon_state = "pod_glow_green"
	plane = POD_PLANE
	appearance_flags = KEEP_APART

/obj/effect/pod_landingzone
	icon = 'lz.dmi'
	icon_state = "LZ"

/obj/structure/supplypod
	name = "supply pod"
	icon = 'pods.dmi'
	icon_state = "pod"
	pixel_x = -16
	layer = 2.9
	appearance_flags = KEEP_TOGETHER | PIXEL_SCALE | LONG_GLIDE
	var/door = "pod_door"
	var/decal = "decal"
	var/opened = FALSE
	var/obj/effect/engineglow/glow_effect
	var/obj/effect/supplypod_rubble/rubble

/obj/effect/supplypod_rubble
	icon = 'pods.dmi'
	icon_state = "rubble_bg"
	pixel_x = -16
	layer = 2.8

/obj/structure/supplypod/New()
	..()
	set_style()

/obj/structure/supplypod/proc/set_style()
	icon_state = "pod"
	update_appearance()

/obj/structure/supplypod/proc/update_appearance()
	overlays.Cut()
	// try_make_rubble(): the rubble's foreground, KEEP_APART|RESET_TRANSFORM, in the (still turned) pod
	if(rubble)
		var/mutable_appearance/rubble_overlay = new()
		rubble_overlay.icon = 'pods.dmi'
		rubble_overlay.icon_state = "rubble_fg"
		rubble_overlay.plane = FLOAT_PLANE
		rubble_overlay.layer = FLOAT_LAYER
		rubble_overlay.appearance_flags = KEEP_APART|RESET_TRANSFORM
		rubble_overlay.transform = matrix().Translate(-16 - pixel_x, 0)
		overlays += rubble_overlay
	if(opened)
		var/icon/masked_decal = new(icon, decal)
		var/icon/door_masker = new(icon, door)
		door_masker.MapColors(0,0,0,1, 0,0,0,1, 0,0,0,1, 1,1,1,0, 0,0,0,1)
		door_masker.SwapColor("#ffffffff", null)
		door_masker.Blend("#000000", ICON_SUBTRACT)
		masked_decal.Blend(door_masker, ICON_ADD)
		overlays += masked_decal
		return
	var/icon/masked_door = new(icon, door)
	var/icon/fin_masker = new(icon, "mask_bottomfin")
	fin_masker.MapColors(0,0,0,1, 0,0,0,1, 0,0,0,1, 1,1,1,0, 0,0,0,1)
	fin_masker.SwapColor("#ffffffff", null)
	fin_masker.Blend("#000000", ICON_SUBTRACT)
	masked_door.Blend(fin_masker, ICON_ADD)
	overlays += masked_door
	overlays += decal

/obj/structure/supplypod/proc/add_glow()
	glow_effect = new(src) // tg: in the pod, and in its vis_contents
	vis_contents += glow_effect

/obj/structure/supplypod/proc/end_glow()
	vis_contents -= glow_effect
	glow_effect = null

/proc/launch_pod(turf/T)
	// The launcher clones its pod into a holding area on the CentCom level (another z), not nullspace
	var/obj/structure/supplypod/pod = new(pod_holding ? locate(3, 3, 2) : null)
	var/obj/effect/pod_landingzone/lz = new(T)
	animate(lz, transform = matrix().Turn(90), time = 30)
	sleep(30) // POD_TRANSIT
	pod.add_glow()
	pod.update_appearance()
	pod.loc = T
	var/angle = rand(70, 110)
	pod.pixel_x = cos(angle) * 32 * pod_height
	pod.pixel_z = sin(angle) * 32 * pod_height
	var/rotation = arctan(pod.pixel_z, pod.pixel_x)
	pod.transform = matrix().Turn(rotation)
	pod.layer = 5
	pod.plane = POD_PLANE
	animate(pod, pixel_z = -1 * abs(sin(rotation)) * 4, pixel_x = -16 + (sin(rotation) * 20), time = pod_fall, easing = LINEAR_EASING)
	sleep(pod_fall) // POD_FALLING
	if(pod_missile) // effectMissile: deleted the moment it lands
		del(lz)
		del(pod)
		world.log << "POD opened [T.x] [T.y]"
		return
	// end_launch(): rubble (new obj and the pod's overlays), plane and layer back, glow out; open 3 s later
	pod.rubble = new /obj/effect/supplypod_rubble(T)
	pod.update_appearance()
	pod.layer = initial(pod.layer)
	pod.plane = initial(pod.plane)
	pod.end_glow()
	del(lz)
	world.log << "POD landed [T.x] [T.y]"
	sleep(30) // POD_OPENING
	pod.opened = TRUE
	pod.update_appearance()
	world.log << "POD opened [T.x] [T.y]"

// DEV-50: the admin pod launcher's pods (missile mode, its fall delay): start HEIGHT tiles up on the circle (the
// /tg/ pod_landingzone uses 32 px times its smoke count), fall in FALL ds, deleted on landing when MISSILE
var/pod_height = 4
var/pod_fall = 4
var/pod_missile = 0
var/pod_holding = 0

/mob/verb/podmode(height as num, fall as num, missile as num, holding as num)
	set hidden = 1
	pod_height = height
	pod_fall = fall
	pod_missile = missile
	pod_holding = holding

/mob/verb/pods(n as num)
	set hidden = 1
	var/list/spots = list()
	for(var/turf/T in range(5, locate(8, 8, 1)))
		spots += T
	for(var/i in 1 to n)
		var/turf/T = pick_n_take(spots)
		spawn(0)
			launch_pod(T)
		sleep(3)

/proc/pick_n_take(list/L)
	var/i = rand(1, L.len)
	. = L[i]
	L.Cut(i, i + 1)

/mob/verb/clearpods()
	set hidden = 1
	for(var/obj/structure/supplypod/P in world)
		del(P)
