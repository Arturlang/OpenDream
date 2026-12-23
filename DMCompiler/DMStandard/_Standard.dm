#include "_Globals.dm" // This needs to go before the defines
#include "Defines.dm"

//These procs should be in alphabetical order, as in DreamProcNativeRoot.cs
proc/alert(Usr = usr, Message, Title, Button1 = "Ok", Button2, Button3) as text
proc/animate(Object, time, loop, easing, flags, delay, tag, command, pixel_x, pixel_y, pixel_z, pixel_w, icon_w, icon_z, maptext, maptext_width, maptext_height, maptext_x, maptext_y, dir, alpha, transform, color, luminosity, infra_luminosity, layer, glide_size, icon, icon_state, invisibility, suffix) as null
proc/ascii2text(N) as text
proc/block(atom/Start, atom/End, StartZ, EndX=Start, EndY=End, EndZ=StartZ) as /list
proc/bounds_dist(atom/Ref, atom/Target) as num
proc/ceil(A) as num
proc/ckey(Key) as text|null
proc/ckeyEx(Text) as text|null
proc/clamp(Value, Low, High) as /list|num|null
proc/cmptext(T1) as num
proc/cmptextEx(T1) as num
proc/copytext(T, Start = 1, End = 0) as text|null
proc/copytext_char(T,Start=1,End=0) as text|null
proc/CRASH(msg) as null
proc/fcopy(Src, Dst) as num
proc/fcopy_rsc(File) as /file|null
proc/fdel(File) as num
proc/fexists(File) as num
proc/file(Path) as /file
proc/file2text(File) as text|null
proc/filter(type, ...)
proc/findtext(Haystack, Needle, Start = 1, End = 0) as num
proc/findtext_char(Haystack, Needle, Start = 1, End = 0) as num
proc/findtextEx(Haystack, Needle, Start = 1, End = 0) as num
proc/findtextEx_char(Haystack, Needle, Start = 1, End = 0) as num
proc/findlasttext(Haystack, Needle, Start = 0, End = 1) as num
proc/findlasttext_char(Haystack, Needle, Start = 0, End = 1) as num
proc/findlasttextEx(Haystack, Needle, Start = 0, End = 1) as num
proc/findlasttextEx_char(Haystack, Needle, Start = 1, End = 0) as num
proc/flick(Icon, Object)
proc/flist(Path) as /list
proc/floor(A) as num
proc/fract(n) as num
proc/ftime(File, IsCreationTime = 0) as num
proc/generator(type, A, B, rand) as /generator
proc/get_step_to(Ref, Trg, Min=0) as num
proc/get_steps_to(Ref, Trg, Min=0) as /list
proc/gradient(A, index)
proc/hascall(Object, ProcName) as num
proc/hearers(Depth = world.view, Center = usr) as /list
proc/html_decode(HtmlText) as text
proc/html_encode(PlainText) as text
proc/icon_states(Icon, mode = 0) as text|null
proc/image(icon, loc, icon_state, layer, dir, pixel_x, pixel_y)
proc/isarea(Loc1) as num
proc/isfile(File) as num
proc/isicon(Icon) as num
proc/isinf(n) as num
proc/islist(Object) as num
proc/isloc(Loc1) as num
proc/ismob(Loc1) as num
proc/isobj(Loc1) as num
proc/ismovable(Loc1) as num
proc/isnan(n) as num
proc/isnull(Val) as num
proc/isnum(Val) as num
proc/ispath(Val, Type) as num
proc/istext(Val) as num
proc/isturf(Loc1) as num
proc/json_decode(JSON, flags)
proc/json_encode(Value, flags)
proc/length_char(E) as num
proc/lerp(A, B, factor)
proc/list2params(List) as text
proc/load_ext(LibName, FuncName)
proc/lowertext(T) as text
proc/max(A) as num|text|null
proc/md5(T) as text|null
proc/min(A) as num|text|null
proc/noise_hash(...) as num
	return 0.5
proc/nonspantext(Haystack, Needles, Start = 1) as num
proc/nonspantext_char(Haystack, Needles, Start = 1) as num
proc/num2text(N, A, B) as text
proc/orange(Dist = 5, Center = usr) as /list|null // NOTE: Not sure if return types have BYOND parity
proc/oview(Dist = 5, Center = usr) as /list
proc/oviewers(Depth = 5, Center = usr) as /list
proc/ohearers(Depth = world.view, Center = usr) as /list
proc/params2list(Params) as /list
proc/pixloc(x, y, z)
proc/rand(L, H) as num
proc/rand_seed(Seed) as null
proc/range(Dist, Center) as /list|null // NOTE: Not sure if return types have BYOND parity
proc/ref(Object) as text
proc/refcount(var/Object) as num
proc/replacetext(Haystack, Needle, Replacement, Start = 1, End = 0) as text|null
proc/replacetext_char(Haystack, Needle, Replacement, Start = 1, End = 0) as text|null
proc/replacetextEx(Haystack, Needle, Replacement, Start = 1, End = 0) as text|null
proc/replacetextEx_char(Haystack, Needle, Replacement, Start = 1, End = 0) as text|null
proc/rgb(R, G, B, A, space) as text|null
proc/rgb2num(color, space = COLORSPACE_RGB) as /list
proc/roll(ndice = 1, sides) as num
proc/round(A, B) as num
proc/sha1(input) as text|null
proc/shutdown(Addr,Natural = 0)
proc/sign(A) as num
proc/sleep(Delay)
proc/sorttext(T1, T2) as num
proc/sorttextEx(T1, T2) as num
proc/sound(file, repeat, wait, channel, volume)
proc/spantext(Haystack,Needles,Start=1) as num
proc/spantext_char(Haystack,Needles,Start=1) as num
proc/splicetext(Text, Start = 1, End = 0, Insert = "") as text|null
proc/splicetext_char(Text, Start = 1, End = 0, Insert = "") as text|null
proc/splittext(Text, Delimiter, Start = 1, End = 0, include_delimiters = 0) as /list
proc/splittext_char(Text, Delimiter, Start = 1, End = 0, include_delimiters = 0) as /list
proc/stat(Name, Value)
proc/statpanel(Panel, Name, Value)
proc/text2ascii(T, pos = 1) as text
proc/text2ascii_char(T, pos = 1) as text
proc/text2file(Text, File)
proc/text2num(T, radix = 10) as num|null
proc/text2path(T)
proc/time2text(timestamp, format) as text
proc/trimtext(Text) as text|null
proc/trunc(n) as num
proc/turn(Dir, Angle)
proc/typesof(Item1) as /list
proc/uppertext(T) as text
proc/url_decode(UrlText) as text
proc/url_encode(PlainText, format = 0) as text
proc/values_cut_over(Alist, Max, inclusive = 0) as num
proc/values_cut_under(Alist, Min, inclusive = 0) as num
proc/values_dot(A, B) as num
proc/values_product(Alist) as num
proc/values_sum(Alist) as num
proc/vector(x, y, z) as /vector
proc/view(Dist = 5, Center = usr) as /list
proc/viewers(Depth, Center = usr) as /list
proc/walk(Ref, Dir, Lag = 0, Speed = 0)
proc/walk_rand(Ref,Lag = 0,Speed = 0)
proc/walk_to(Ref, Trg, Min = 0, Lag = 0, Speed = 0)
proc/walk_towards(Ref,Trg,Lag=0,Speed=0)
proc/winclone(player, window_name, clone_name)
proc/winexists(player, control_id) as text
proc/winget(player, control_id, params)
proc/winset(player, control_id, params)

#include "Types\AList.dm"
#include "Types\Callee.dm"
#include "Types\Client.dm"
#include "Types\Database.dm"
#include "Types\Datum.dm"
#include "Types\Exception.dm"
#include "Types\File.dm"
#include "Types\Filter.dm"
#include "Types\Generator.dm"
#include "Types\Icon.dm"
#include "Types\Image.dm"
#include "Types\List.dm"
#include "Types\Matrix.dm"
#include "Types\OdGrid.dm"
#include "Types\OdLogin.dm"
#include "Types\Mutable_Appearance.dm"
#include "Types\Particles.dm"
#include "Types\PixLoc.dm"
#include "Types\Regex.dm"
#include "Types\Savefile.dm"
#include "Types\Sound.dm"
#include "Types\Vector.dm"
#include "Types\World.dm"
#include "Types\Atoms\_Atom.dm"
#include "Types\Atoms\Area.dm"
#include "Types\Atoms\Mob.dm"
#include "Types\Atoms\Movable.dm"
#include "Types\Atoms\Obj.dm"
#include "Types\Atoms\Turf.dm"
#include "UnsortedAdditions.dm"

/proc/step(atom/movable/Ref as /atom/movable, var/Dir, var/Speed=0) as num
	//TODO: Speed = step_size if Speed is 0
	var/NewLoc = get_step(Ref, Dir)
	if (!NewLoc || NewLoc == Ref.loc)
		return 0

	// A held key latched across a ship's hull edge steps in another dir: Move() gets that one (the facing)
	return Ref.Move(NewLoc, od_step_dir(Ref, Dir)) ? 1 : 0

/proc/step_away(atom/movable/Ref as /atom/movable, /atom/Trg, Max, Speed=0) as num
	// Max left out is world.view + 1. The move dir is the dir of the step taken.
	// No step is 0; a step for a turf calls Move() on it, an error as in BYOND.
	var/NewLoc = get_step_away(Ref, Trg, Max)
	if (!NewLoc)
		return 0
	return Ref.Move(NewLoc, get_dir(Ref, NewLoc)) ? 1 : 0

/proc/step_to(atom/movable/Ref, atom/Trg, Min = 0, Speed = 0) as num
	// The first step of get_step_to(): round obstacles, or towards the closest tile it can reach. 1 or 0.
	// Unlike get_step_to(), Min is get_dist() and a Trg inside another atom counts where that atom is (BYOND 516).
	if (isnum(Min) && Min > 0 && get_dist(Ref, Trg) <= Min)
		return 0
	while (ismovable(Trg) && Trg.loc && !isturf(Trg.loc))
		Trg = Trg.loc
	var/NewLoc = get_step_to(Ref, Trg, 0)
	if (!NewLoc)
		// No step: it still turns to face Trg
		if (ismovable(Ref) && isloc(Trg))
			var/face = get_dir(Ref, Trg)
			if (face)
				Ref.dir = face
		return 0
	return Ref.Move(NewLoc, get_dir(Ref, NewLoc)) ? 1 : 0

/proc/walk_away(Ref,Trg,Max=5,Lag=0,Speed=0)

proc/get_dist(atom/Loc1, atom/Loc2) as num
proc/__od_set_blocker(atom/movable/Mover, atom/Blocker)
proc/__od_take_blocker(atom/movable/Mover)
proc/__od_gc_heap()
proc/__od_gc_stats()
proc/__od_proc_profile(file)
proc/__od_level_place(z, host_z, x, y, angle)
proc/__od_level_bounds(z, x1, y1, x2, y2)
proc/__od_grid_stats(cmd)
// OpenDream only, lines across a flying ship's hull: see Types/OdGrid.dm
proc/get_step_world(atom/Ref, Dir)
proc/locate_world(X, Y, Z)
proc/get_offset_world(atom/Ref, atom/Trg)
proc/od_step_dir(atom/Ref, Dir)
// OpenDream only, space drift not tied to tiles (PHYS-2). od_drift(): Movable (on a turf) drifts at VelX, VelY tiles a
// second (x east, y north) from its place now; again: a new velocity; 0, 0: as od_drift_stop(). The engine moves it each
// tick and draws it between tiles; loc is the tile its centre is in (Movable.od_drift_step(T, Dir), default Move(), when
// the centre crosses an edge: Entered, Exited once a tile). Before its edge goes into the next tile,
// Movable.od_drift_blocked(T, Dir) is asked at contact (default: T.Enter(), Bump by Move() when refused; tiles further
// ahead: Movable.od_drift_ahead(T, Dir), which must not act); blocked: it stops against
// T at its loc's centre. od_drift_stop(): it halts where it is and rests between tiles; a move ends the rest (the client
// glides from the drawn place). od_drift_info(): list(VelX, VelY, OffsetX, OffsetY) (offset from loc's centre in
// tiles) while it drifts or rests, else null. A step by other code to a tile beside glides on top of the drift (at
// glide_size); a stop during that glide halts at its end. Movable.od_drift_ended() is called when a drift ends.
// Trail = 1 (a walk with no momentum, PHYS-3): the client draws it behind the server (never ahead), so a slower speed
// and od_drift_stop(M, Now = 1) take effect at once with no run-on.
proc/od_drift(atom/movable/Movable, VelX = 0, VelY = 0, Trail = 0)
// OpenDream only (ship grids): a new level for a ship, world.maxz + 1, with no turfs: locate() and block() on it find
// none until a ship flies there (its turfs and a margin of world.turf round them). Give it to /datum/od_grid use_level().
proc/od_new_ship_level()
// od_drift_stop(M, Centre = 1): on at its speed to its loc's centre, then it halts (onto the grid). A slower velocity
// the same way: on at the old speed to its loc's centre first (as a step's glide ends there). A stop against a block
// keeps its place across the way it moved. Now = 1 on a Trail drift: it halts where it is this tick.
proc/od_drift_stop(atom/movable/Movable, Centre = 0, Now = 0)
proc/od_drift_info(atom/movable/Movable)
// OpenDream only, engine lighting (PERF-11): the client draws light from these sources on the plane od_light_plane()
// names, at its layer. od_set_light(): Range and Power as /tg/'s light_range and light_power (below 0 takes light
// away), Color a colour text, Height added under the falloff's square root; Range 0 or Power 0 removes the light.
// Angle under 360: a fan about Dir (tg's light_angle, light_dir). OffsetX/Y: the light's place from its turf's centre in
// tiles (tg: pixel offset / 32). Turf: the light stays on that turf (the game picks it, as tg's source_turf); with no
// Turf it follows Atom: Atom's turf, or the turf of the movable that holds it (one level, tg's top atom); off elsewhere.
// od_light_plane(null) turns the drawing off; Invisibility: clients with a lower see_invisible do not draw the light
// (tg's lighting objects have invisibility 20).
// Holder: the movable that holds the light (tg's overlay light current_holder): the light is drawn where the holder is
// drawn, with its glide. Dynamic: a moving light (tg's overlay lights), drawn per pixel on the dynamic plane, not in
// od_lumcount; Cast: tiles it goes forward along the holder's dir up to a wall; Beam: narrow across that dir; Walls:
// walls stop it (0: it passes walls, as tg's overlay lights).
proc/od_set_light(atom/Atom, Range, Power, Color, Height = 1, Angle = 360, Dir = NORTH, OffsetX = 0, OffsetY = 0, turf/Turf, atom/movable/Holder, Dynamic = 0, Cast = 0, Beam = 0, Walls = 1)
// od_light_anim(Atom, Kind, Speed, Depth, Phase): Atom's engine light changes by itself on each client that has
// "Animated lights" on (menu OpenDream > Light effects), sent once, no server work after. Kind: "flicker", "pulse",
// "failing" (mostly on, some seconds it stutters off), "fire"; null or "" ends it. Speed: cycles a second (pulse) or
// how fast the others change; Depth 0..1: how far the power drops; Phase: a share of a cycle. Kept while the light is
// off or set again. od_lumcount() and the game's own light levels keep the base power.
proc/od_light_anim(atom/Atom, Kind, Speed = 1, Depth = 0.5, Phase = 0)
// With Z: the plane of that level's light only (tg's offset planes per z); a level with none uses the plain call's.
// Dynamic: the same for the plane of moving lights.
proc/od_light_plane(Plane, Layer, Invisibility = 0, Z, Dynamic = 0)
// od_lumcount(Atom): the light level of Atom's turf from those sources, as /tg/'s get_static_lumcount(0, 1) before its
// clamp (r + g + b of the 4 corners / 12). Moved sources count from the next tick, as tg's SSlighting.
proc/od_lumcount(atom/Atom)
// od_light_tile(Turf, Lit): the light is drawn on Turf or not. A level where it was never called has light on every
// turf; after the first call only turfs set Lit have it (/tg/: the turfs that would have a lighting object), and the
// plane keeps what the game draws on the others.
proc/od_light_tile(turf/Turf, Lit = 1)
// od_light_hide(Icon): a player who turned engine lighting on (menu OpenDream > Engine lighting; off by default) does
// not see this icon file: the game's own light objects that the engine's light takes the place of (/tg/: the lighting
// object icon, the overlay light icons). Players with it off see the game's light as before.
proc/od_light_hide(Icon)
// od_light_force(On = 1): every player sees the engine's light, whatever their menu choice (a game whose round has
// only the engine's light). od_light_force(0): each player picks again.
proc/od_light_force(On = 1)
// od_sight_rays(On = 1): the SS14 vision mode: what every eye sees (view(), viewers(), hearers(), oview(), the tiles each
// client draws) is a tile whose centre or one of 4 points at (+-0.3, +-0.3) from it a straight line from the eye's
// tile centre reaches past every opaque tile of every level and flying ship.
// od_sight_rays(0): BYOND's view (the default). Returns the mode before. Also server config opendream.sight_rays.
proc/od_sight_rays(On = 1)
// od_sight_picture_choice(On = 1): each player picks the rule their own picture is drawn by (menu OpenDream > SS14
// vision, saved per player): the hidden tiles and the shading. view() and the rest keep the server's rule, so a player
// whose pick differs sees a picture that does not match the game's sight checks. 0: every picture follows the server's
// rule (the default). Returns the setting before. Also server config opendream.sight_picture_choice.
proc/od_sight_picture_choice(On = 1)
// od_sight_plane(Plane, Z): the SS14 vision shading of an eye on level Z also fades out this plane, for a plane the light
// plane does not darken (/tg/'s space). The light plane of the level (od_light_plane) has the shading in any case. A
// null Plane ends it.
proc/od_sight_plane(Plane, Z)
// od_zerog_walk_choice(On = 1): each player may pick "Zero-g pixel movement" (menu OpenDream, saved per player, off by
// default). 0: the entry is disabled (the default). Returns the setting before. Also server config
// opendream.zerog_walk_choice. od_zerog_walk(Player): 1 if that client (or mob's client) picked it, else 0 (also 0
// with no client or when players may not pick). The game decides what the pick does.
proc/od_zerog_walk_choice(On = 1)
proc/od_zerog_walk(Player)
// od_shuttle_camera(Player): that client's (or mob's client's) Shuttle camera pick, 0 Ship up, 1 World up (0 with no
// client). With World up the screen keeps north up on a turned ship: a game turns the move keys to the view.
proc/od_shuttle_camera(Player)
// od_token_hash(Token): SHA-256 of a login token as hex text, to store and find tokens by (/datum/od_login)
proc/od_token_hash(Token) as text|null
proc/__od_login_new_hash(Id)
proc/__od_login_new_token()
// od_grav_walk_choice(On = 1), od_grav_walk(Player): the same for "Pixel movement with gravity" (server config
// opendream.grav_walk_choice, player cvar opendream.grav_walk). The game decides what the pick does.
proc/od_grav_walk_choice(On = 1)
proc/od_grav_walk(Player)
// Multi-z (tg's multiz light): od_light_zlink(Z, Down = 1): level Z has level Z - 1 below it. od_light_zopen(Turf,
// Open = 1): Turf is open to the level below (tg's transparent turf). A source's light goes down through open turfs onto
// the clear turfs under them, and up onto open clear turfs above, with the levels between counted in the falloff
// (sqrt(dx^2 + dy^2 + dz^2 + height)); in od_lumcount and in what clients draw.
proc/od_light_zlink(Z, Down = 1)
proc/od_light_zopen(turf/Turf, Open = 1)
// od_light_cone(Icon, State = "light"): a moving light with Cast draws this image round its holder too, the frame of the
// holder's dir, centred on it, BLEND_ADD at alpha min(120, |power| * 60 + 15) (tg's light_cone.dmi); walls stop it as
// the light. With none: a fan of 45 degrees each side.
proc/od_light_cone(Icon, State = "light")
proc/get_step_towards_world(atom/Ref, atom/Trg)
	return get_step_world(Ref, get_dir(Ref, Trg))

proc/get_step_towards(atom/movable/Ref, /atom/Trg)
	var/dir = get_dir(Ref, Trg)

	return get_step(Ref, dir)

// Native: obstacles, Max (left out: world.view + 1)
proc/get_step_away(atom/movable/Ref, /atom/Trg, Max)

proc/get_step_rand(atom/movable/Ref)
	// BYOND's implementation seems to be heavily weighted in favor of Ref's dir.
	var/dir = pick(NORTH, SOUTH, EAST, WEST, NORTHEAST, SOUTHEAST, SOUTHWEST, NORTHWEST)

	return get_step(Ref, dir)

proc/step_towards(atom/movable/Ref as /atom/movable, /atom/Trg, Speed) as num
	return Ref.Move(get_step_towards(Ref, Trg), get_dir(Ref, Trg)) ? 1 : 0

proc/step_rand(atom/movable/Ref, Speed=0)
	var/target = get_step_rand(Ref)
	return Ref.Move(target, get_dir(Ref, target)) ? 1 : 0

proc/jointext(List, Glue, Start = 1, End = 0) as text

proc/lentext(T) as num
	return length(T)

proc/winshow(player, window, show=1)
	winset(player, window, "is-visible=[show ? "true" : "false"]")
