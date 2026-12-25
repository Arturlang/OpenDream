// OpenDream only (#ifdef OPENDREAM): a shuttle grid that flies over a host level in real time and docks to it, as
// SS14 flies and docks shuttles. Units: tiles, seconds, degrees. Angles turn counterclockwise; 0 is the turfs as
// built (ship north is host north). Host x and y are turf coordinates: x = 3 is the centre of turfs with x 3.
//
// The ship's turf objects stay the same objects all the time (refs, vars, contents, area): only their x, y, z change.
//
// new /datum/od_grid(turf/corner1, turf/corner2): the block of turfs is a ship, docked where it is. Nothing moves
// until undock(). (A /tg/ shuttle at the station.)
// new /datum/od_grid(turf/corner1, turf/corner2, list/turfs): only these turfs of the block are the ship (any shape,
// with gaps, as SS14 grids). The other turfs of the block stay on the host at undock() and dock(). A hull tile built
// on the ship's level in flight joins the ship at the next dock.
//
// Hull tiles: a ship turf is a tile when its od_ship_block is 1, or when that is null and it is not world.turf's
// type. Other ship turfs (a hole, a destroyed floor, a game's space type) are plain space: no collision, no mass, drawn
// see-through, and a thing that goes there goes to the turf at that place in the world.
// new /datum/od_grid(z, host_z): an existing level flies over host_z (all its turfs, or the bounds the test proc
// __od_level_bounds set).
//
// Docked: the ship's turfs are turfs of the host level (host x, y, z), so locate(), get_step(), Move(), view() and
// the rest see them as part of the map. The host turfs they cover wait off the map and come back at undock().
// set_input(), place() and set_velocity() do nothing. x and y are the centre of its turfs, angle is 0.
//
// undock(): the ship flies, at rest, where it sat. Its frame is the host's as it sat: a ship that docked turned has
// its turfs laid out turned from then on (see dock()), and its angle is 0. Where a ship made docked sat, the host gets
// world.turf and world.area.
//
// In flight the ship moves each tick from its input (set_input) and stops only by brake, damping or a collision. Its
// pivot is the centre of its turfs; x and y are where the pivot is on the host.
//
// Collision (as SS14 grids): the ship's tiles are its turfs that are not of world.turf's type, each a solid square
// turned with the ship. It hits dense host turfs, host turfs it may not fly over (fly_over: built floors), dense
// anchored movables on host turfs (collide_objs), every
// non-space turf of a ship docked on the host, the edge of the host, and other flying ships. It never goes into them
// (also not at max_speed: the tick is cut into small steps). It bounces with restitution (SS14 0.1; under 0.5 tiles/s
// it just stops) and Coulomb friction; the velocity and turn change by impulse, mass 800 a tile (SS14). Ships push each
// other by their masses. A ship in its final dock approach is not moved by hits. place() is a jump: a ship placed into
// something is not thrown out, it can fly out. With collide = FALSE the ship flies through everything and only its
// pivot is kept on the host (before stage 6).
// Each new contact faster than impact_min_speed calls on_collide(impact) before it is solved (one call for each host
// tile, other ship tile pair, or side of the host). Return TRUE (or set impact.passable) when the thing broke: it then
// does not block this tick and the next, and the ship loses impact.slowdown of its velocity (SS14: half, a lerp to the
// inelastic velocity) and goes on. After the tick, after_collide(impact) gets the velocity change (dv_x, dv_y, dw),
// for what is thrown about on board. on_out_of_bounds() is called once when the ship touches an edge of the host.
// The defaults do nothing.
//
// dock(ship_port, ship_dir, host_port, host_dir, force): ports are a ship turf and a host turf, each with the dir it
// faces out (cardinal). Docked, the ship's port turf is next to the host port turf on its host_dir side, facing it.
// Without force the ship must pass can_dock(); it then moves to the dock pose over dock_time seconds (input ignored),
// waits two ticks, and docks. With force it is placed and docked at once from any pose (blockers are ignored).
// At the dock the ship's frame becomes the host's. A dock turned a quarter turn or more turns the ship's atoms, so it
// looks the same as just before: dir, pixel_x/y, pixel_w/z of turfs and movables on them, step_x/y and bound_* of
// movables. Then on_rotate(quarter_turns) is called (1 to 3, counterclockwise) for what the game turns itself, then
// on_dock(). Host movables under the ship go onto the ship turfs over them (they keep their place).
//
// del (or release()) ends the ship. Docked, its turfs stay where they are. In flight it lands: it docks where it is,
// rounded to whole tiles and a quarter turn, with no checks (the host turfs under it are lost; host movables there
// go onto the ship's turfs).
/datum/od_grid
	// Read-only, updated each tick
	var/x // Pivot on the host, tiles
	var/y
	var/angle // Degrees counterclockwise, 0 to 360
	var/vel_x // Tiles a second
	var/vel_y
	var/angular_velocity // Degrees a second, counterclockwise
	var/speed // Length of the velocity
	var/host_z
	var/ship_z // Level of the ship's turfs now (host_z when docked), 0 after release
	var/list/turfs // The ship's turfs (a new list on each read)
	var/docked // TRUE while docked
	var/docking // TRUE in the final approach of dock()
	var/turf/docked_to // The host port turf given to dock(), while docked
	var/dock_reason // Why the last can_dock() or dock() said no: "too far", "too turned", "too fast", "blocked", "off host", "other ship" (a docked ship is there: refused even by force), "bad port", "docked", "docking"; "" for yes
	var/list/dock_blockers // What blocked the last can_dock() or dock()

	// Tuning; SS14 values where SS14 has one
	var/thrust = 4 // Acceleration of each ship axis, tiles/s^2
	var/turn_thrust = 90 // Angular acceleration, degrees/s^2
	var/max_speed = 60 // Tiles a second (SS14 BaseMaxLinearVelocity)
	var/max_turn = 229.183 // Degrees a second (SS14 MaxAngularVelocity, 4 radians a second)
	var/damping = 0.05 // Speed lost a second, as a part of it (SS14: air friction 0.2 x shuttle modifier 0.25)
	var/brake_factor = 1.5 // The brake uses thrust times this (SS14 BrakeCoefficient)
	var/dock_range = 1.2 // Most distance between the port centres (SS14 DockRange)
	var/dock_angle = 15 // Each port faces the other within this, degrees (SS14 AlignmentTolerance)
	var/dock_max_speed = 2 // Tiles a second (SS14 has no limit)
	var/dock_max_turn = 20 // Degrees a second
	var/dock_time = 0.5 // Seconds of the final approach
	var/turn_atoms = 1 // 0: a quarter-turn dock does not turn dir and offsets itself; on_rotate() is still called
	// 0 (SS14): a dock holds the ship as its own grid at the dock pose; its turfs stay on its level (x, y, z do not
	// change), drawn as it is turned (no re-lay, no on_rotate()); docked is TRUE, ship_z stays its level, undock() is
	// instant. Each place in the world is still one turf: steps, view, lines and the rest cross the seam as in flight.
	// release() or del lands it into the host level as before. 1: the old merge into the host level.
	var/dock_merge = 1
	// 1: the SS14 model's hull rules. Hull tiles join and leave in flight (on_tiles_changed()), a level the engine makes
	// for the ship is sized to it (and a margin), and od_ship_block 0 turfs on its level are not hull. Set it before
	// undock() or use_level() (new(z, host_z) flies at once: there as the type's value). 0 (default): as before. A
	// game of the SS14 model sets this and dock_merge = 0.
	var/ss14 = 0

	// Collision (stage 6)
	var/mass // Read-only: 800 for each tile (turf not of world.turf's type), SS14 units
	var/restitution = 0.1 // Bounce, 0 to 1 (SS14 grid fixtures)
	var/friction = 0.4 // Coulomb friction (Robust default contact friction)
	var/collide = TRUE // FALSE: flies through everything
	var/collide_objs = TRUE // Dense anchored host movables block it
	// A host turf's own od_ship_block (1 or 0, Turf.dm) decides first; these lists are for turfs where it is null.
	// Host turf types the hull may be over (and their subtypes), a list. Any other host turf stops it as a wall does:
	// no ship over built floors (SHUTTLE-16). Null: world.turf's type and its subtypes. A game puts its natural
	// ground here (space, open space, planet ground). Set a new list to change it (changes inside it are not seen).
	// The final dock approach does not collide (the dock's own place may be anything).
	var/list/fly_over
	// Or the other way round: host turf types (and subtypes) the hull may NOT be over, a list; all others are free
	// (a game lists its built floors and walls: the ship flies over any planet ground). When set, fly_over is not used.
	var/list/no_fly_over
	var/impact_min_speed = 0.1 // Tiles a second: slower new contacts call no on_collide()

	// Boarding (SHUTTLE-4). The hull is the ship's turfs that are not of world.turf's type. In flight each place in
	// the world is one turf: the hull turf of a ship there, else the host turf.
	// get_step() (and so step(), walk() and Move(get_step()) in games) goes across the hull edge: a step off the hull
	// on the ship's level gives the turf at that place in the world (the host turf, or another ship's hull); a step on
	// a host level onto a hull tile gives that ship turf, or null when the hull moves there faster than
	// board_max_speed. Move() then calls Exit(), Enter(), Cross(), Bump() and the rest on the real turfs. Walls and shut
	// airlocks refuse as on any turf.
	// A movable put on a ship level turf off the hull (loc =, or a step made some other way) goes to the turf at that
	// place in the world: nothing stays off the hull on the ship's level.
	var/board_max_speed = 2 // Tiles a second (default, not decided)
	// Bump: after each flight step, each movable that is not anchored on a host turf whose centre is now under the hull
	// is bumped out: bump_movable(M, T, speed), T the first host turf ahead of the hull there that is not dense and not
	// under a hull (within 8 tiles), never past a dense turf (at one: along it). It is never taken on board. Anchored
	// movables under the moving hull go to run_over(M, speed).
	// Attach: attach(M) holds M (on a host turf next to the hull) to the hull while the ship flies: after each step
	// it goes to the host turf at its place in the ship's frame, by carry_movable(M, T). When it moves by itself to a
	// host turf next to the hull it holds on there (crawls along the hull); anywhere else it lets go. Also at
	// detach(M), at a dock or a release. Each flight step a mob next to the moving hull that does not hold on goes to
	// near_hull(M, speed) (a game can attach() it there: no verb needed).
	var/attach_max_speed = 2 // Tiles a second: attach() takes hold only when the hull there is this slow (default, not decided)
	var/list/attached // Read-only: what holds on now (a new list on each read)
	// hold_on_grid = 1: attach(M) puts M on the ship's level (carry_movable(M, T), T the ship turf beside the hull at
	// its place; its place between tiles kept), so it is turned and carried with the ship and moves in the ship's
	// tiles. There it may go to any ship turf beside the hull (8 ways) or onto the hull (it boards: no hold). A move
	// to any other turf of the ship's level, detach(M), a dock or a release lets go: carry_movable(M, T) to the host
	// turf at its place in the world, its place and velocity kept, the hull's velocity there added (it drifts off).
	// Each flight step a holder whose place in the world is over a dense host turf is knocked off: detach, then
	// bump_movable(M, T, speed).
	var/hold_on_grid = 0

	// Height. DM's z stays the real place of the ship; height is how far it is up from its host level to the next one, 0
	// (the ground) to 1 (the top), and only the hull rules below and the look depend on it. Seen from the ground a ship
	// is drawn larger the higher it is, with its shadow straight under it. On board the ground is drawn smaller. Clients
	// see it change smoothly.
	// Higher than low_height the hull is over what stands on the ground: it meets no objects (collide_objs), bumps
	// nothing out, and nobody steps on board from the ground. Dense turfs still stop it.
	// Off the ground its own walls hide nothing round it; walls down there still hide what's behind them.
	// On a level over another one (below_z) sight goes by that level's turfs: a roof there hides the room under it, a
	// turf with the one below in its vis_contents shows it.
	var/height = 0 // Setting it is a jump, see climb()
	var/climbing // Read-only: TRUE until climb() is done
	var/low_height = 0
	var/top_scale = 1.5 // How much larger than the ground it is drawn at height 1 (1 to 2). On board that much more of the map is sent
	var/fade_height = 0.8 // From here up to height 1 it fades out for those off the ship. 1: it doesn't
	var/shadow = 0.45 // How dark the shadow is, 0 (none) to 1
	var/below_z = 0 // The level under the host level, if there is one: people there see only the shadow, and
	// not under a turf that shows nothing of their level (a roof). 0: none

// Lines across the hull (SHUTTLE-10). In flight a place of one level is seen from another level of the same world (a
// flying ship's level and its host, or two ships over one host) in the frame of the level it is seen from.
// - get_dir(Loc1, Loc2) of two such levels is in Loc1's frame (rounded to a tile), so get_step(Loc1, get_dir(Loc1,
//   Loc2)) goes towards Loc2: step_towards(), walk_towards(), walk_away() and get_step_away() cross. get_dist() counts
//   host tiles, as before.
// - get_step_to(), get_steps_to(), step_to() and walk_to() find a path in Ref's frame. Each cell is the turf at that
//   place in the world, as get_step() of a movable gives it (board_max_speed applies).
// - get_step() of a TURF stays on its level (game code walks turfs, e.g. lighting corners, and must not cross). The
//   world forms below are opt in, for code that means a line in the world (can_see, get_line, projectiles, throws):
//   get_step_world(Ref, Dir): get_step() in Ref's frame, from a turf too, to the turf at that place in the world: a
//     flying ship's hull turf there, else the host turf. No speed limit.
//   get_step_towards_world(Ref, Trg): get_step_world(Ref, get_dir(Ref, Trg)).
//   locate_world(X, Y, Z): the turf at place X, Y of level Z in the world. Z may be a ship's level: off its hull the
//     turf at that place in the world (null off the host).
//   get_offset_world(Ref, Trg): list(dx, dy), Trg's turf centre less Ref's, in tiles of Ref's frame (not rounded
//     across the hull). Null when they are not in one world.
//   With no ship in flight each is the same as get_step(), get_step_towards(), locate() and the x / y difference.
//   A projectile that moves in its level's frame turns its heading by (angle of the old level - angle of the new
//   level) when it changes level: its path is then straight in the world at that moment. Ship speed is not added.

// Held keys across the hull (SHUTTLE-12). A get_step(M, Dir) step that takes M to another level latches Dir: while
// get_step(M, Dir) is asked each tick (the key stays down) the step keeps its world direction, turned into the frame
// M is in now (nearest of 8 dirs). Another dir, or 3 ticks with no such get_step, ends it; so does a crossing back into
// the frame the key was pressed in. M's dir turns with the frame at each level change.
//   od_step_dir(Ref, Dir): the dir get_step(Ref, Dir) steps in now (Dir, or the latched one). Changes nothing. A game
//   that passes the key's dir on to Move() (facing, pushing off in space) passes this one instead.
//   od_key_turned(Movable): for a game that turns held keys itself. Say it each tick before the key's get_step(): the
//   dirs are then taken as they are, in the frame Movable is in now.

// Pilot input, held until set again. Each -1 to 1. forward: along the ship's own +y (its north); strafe: along its
// +x; turn > 0 turns counterclockwise; brake 0 to 1 thrusts against all motion and turning.
/datum/od_grid/proc/set_input(forward = 0, strafe = 0, turn = 0, brake = 0)

// Puts the pivot at x, y of the host, turned angle degrees. Velocity is set to 0 unless keep_velocity.
/datum/od_grid/proc/place(x, y, angle = 0, keep_velocity = 0)

/datum/od_grid/proc/set_velocity(vel_x = 0, vel_y = 0, angular_velocity = 0)

// Goes to a height (0 to 1) over some seconds; then on_height() is called. FALSE when the ship does not fly.
/datum/od_grid/proc/climb(height, time = 0)

// The ship flies on over another level, at the same x and y and with the same velocity, at this height there. A climb()
// ends. FALSE, with no change, when it does not fly or host_z is a ship's level.
/datum/od_grid/proc/change_host(host_z, height = 0)

// climb() is done
/datum/od_grid/proc/on_height(height)

// The host turf under the centre of ship turf T now (null if off the host). Docked: T itself. In flight T may be any
// turf of ship_z, also one off the ship (where a thing that leaves the ship is on the host).
/datum/od_grid/proc/get_host_turf(turf/T)

// A ship made docked that has not flown yet flies on level z (the game's own empty level; the default is a new level
// made at the first undock). Turfs of z that are not the ship's are not drawn. FALSE, with no change, if the ship has
// a level already, or z is the host, a level of another ship, or a host of ships.
/datum/od_grid/proc/use_level(z)

// The ship turf over the centre of host turf T now (null if no ship turf there). Docked: T itself if it is the ship's.
/datum/od_grid/proc/get_ship_turf(turf/T)

// Ends the ship (see above). FALSE, with no change, when a turf would land off the host.
/datum/od_grid/proc/release()

// TRUE if the ship can dock at the ports now: in flight, the port centres within dock_range, each port facing the
// other within dock_angle (SS14 SharedDockingSystem.CanDock), speed and turn within dock_max_speed and dock_max_turn,
// all of the ship on the host, and dock_blocked() empty for each host turf it would cover. Sets dock_reason and
// dock_blockers.
/datum/od_grid/proc/can_dock(turf/ship_port, ship_dir, turf/host_port, host_dir)

// See above. TRUE if the dock started (or, with force, was done).
/datum/od_grid/proc/dock(turf/ship_port, ship_dir, turf/host_port, host_dir, force = 0)

// See above. FALSE if not docked.
/datum/od_grid/proc/undock()

// What keeps the ship from covering host turf T: null, an atom, or a list of atoms. Default: T if it is not of
// world.turf's type, and each dense movable on T. Override for a game's own rule.
/datum/od_grid/proc/dock_blocked(turf/T)

// M (on a host turf, in flight) holds on to the hull. FALSE when the ship does not fly, M is not next to the hull, or
// the hull moves there faster than attach_max_speed.
/datum/od_grid/proc/attach(atom/movable/M)

// M lets go. FALSE if it did not hold on.
/datum/od_grid/proc/detach(atom/movable/M)

// The hull came over M: move it to T. Default: Move(), and if that is refused, put it there. A game hurts or throws it.
/datum/od_grid/proc/bump_movable(atom/movable/M, turf/T, speed)
	if(!M.Move(T))
		M.loc = T

// M holds on to the hull: move it to T. Default: put it there. M lets go if it is not on T after this.
/datum/od_grid/proc/carry_movable(atom/movable/M, turf/T)
	M.loc = T

// hold_on_grid: M let go (detach, a dock or release, knocked off) and is on the host now, drifting at the hull's
// velocity there (od_drift(M, 0, 0) keeps that velocity). Default: nothing. A game starts its own drift.
/datum/od_grid/proc/let_go(atom/movable/M)

// An anchored M on a host turf under the hull while the ship moves (each flight step it is there). Default: nothing,
// it stays under the hull. A game breaks what a hull runs over (/tg/: lattices and catwalks, SHUTTLE-16).
/datum/od_grid/proc/run_over(atom/movable/M, speed)

// A mob on a host turf next to the moving hull that does not hold on (each flight step). Default: nothing. A game
// takes hold for it when it floats (SHUTTLE-17: attach(M)).
/datum/od_grid/proc/near_hull(mob/M, speed)

// Called when the ship touches an edge of the host (collide = FALSE: when the pivot reaches it)
/datum/od_grid/proc/on_out_of_bounds()

// A new contact, before it is solved. TRUE (or impact.passable = TRUE): the thing broke, do not block. Do not sleep.
/datum/od_grid/proc/on_collide(datum/od_impact/impact)

// After the tick of the contact: impact.dv_x, dv_y, dw are set
/datum/od_grid/proc/after_collide(datum/od_impact/impact)

// Called after a dock (not after a release)
/datum/od_grid/proc/on_dock()

// Called after undock()
/datum/od_grid/proc/on_undock()

// In flight, once a tick at most: hull turfs built on the ship's level joined the ship (joined, also next to its box:
// the box grows), hull turfs destroyed left it (left; what stood there went to the turf at that place in the world).
// A ship made from a list of turfs is its hull tiles from then on (a dock takes those). Default: nothing.
/datum/od_grid/proc/on_tiles_changed(list/joined, list/left)

// Called when a dock or landing turned the ship's layout, after its atoms were turned (quarter_turns: 1 to 3,
// counterclockwise), so the game can turn what it knows of (smoothing, wall mounts; /tg/ shuttleRotate)
/datum/od_grid/proc/on_rotate(quarter_turns)

// OpenDream only: one contact of a flying /datum/od_grid (see on_collide()). Units: tiles, seconds, degrees, SS14 kg.
/datum/od_impact
	var/datum/od_grid/grid // The ship this is for
	var/kind // "turf", "obj" (a dense anchored movable), "ship" (another flying ship), "edge" (of the host)
	var/other // The turf, the movable, the other ship's /datum/od_grid, or null for the edge
	var/datum/od_grid/other_grid // The other ship (flying, or docked when a docked ship's turf was hit), else null
	var/turf/our_turf // The ship's turf that hit
	var/turf/other_turf // The host turf hit (for the edge: the host turf at the contact), or the other ship's turf
	var/x // Contact point on the host
	var/y
	var/normal_x // Unit normal, from the other thing to this ship
	var/normal_y
	var/speed // Closing speed along the normal, tiles a second
	var/energy // 0.5 x reduced mass x speed^2 (other_mass 0: the ship's mass)
	var/mass // The ship's mass
	var/other_mass // The other ship's, 0 for what does not move
	var/vel_x // The ship's velocity before
	var/vel_y
	var/passable = FALSE // Set in on_collide(): the thing broke, the ship goes on
	var/slowdown = 0.5 // Part of the velocity lost when passable
	var/dv_x // Set before after_collide(): the ship's velocity change over the tick
	var/dv_y
	var/dw // And of its turn, degrees a second
