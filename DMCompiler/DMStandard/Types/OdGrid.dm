// OpenDream only (#ifdef OPENDREAM): a shuttle grid that flies over a host level in real time, as SS14 flies
// shuttles. Units: tiles, seconds, degrees. Angles turn counterclockwise; 0 is the turfs as built (ship north is
// host north). Host x and y are turf coordinates: x = 3 is the centre of turfs with x 3.
//
// new /datum/od_grid(turf/corner1, turf/corner2): the block of turfs and all on them go to a new level (ship_z) at
// the same x and y; the host cells get world.turf and world.area. New() is not called on the moved turfs. The turf
// objects on the ship are new objects with the same type, vars and look: hold ship turfs from turfs, not the old
// host turfs.
// new /datum/od_grid(z, host_z): an existing level flies over host_z (all its turfs, or the bounds the test proc
// __od_level_bounds set).
//
// The ship flies each tick from its input (set_input) and stops only by brake or damping. Its pivot is the centre of
// its turfs; x and y are where the pivot is on the host. The pivot is kept on the host's turfs: at an edge the
// velocity out of it is dropped and on_out_of_bounds() is called once.
// del (or release()) lands the ship: its turfs and all on them go back onto the host turfs under them, the pose
// rounded to whole tiles and quarter turns.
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
	var/ship_z // Level of the ship's own turfs, 0 after release
	var/list/turfs // The ship's turfs (a new list on each read)

	// Tuning; SS14 values where SS14 has one
	var/thrust = 4 // Acceleration of each ship axis, tiles/s^2
	var/turn_thrust = 90 // Angular acceleration, degrees/s^2
	var/max_speed = 60 // Tiles a second (SS14 BaseMaxLinearVelocity)
	var/max_turn = 229.183 // Degrees a second (SS14 MaxAngularVelocity, 4 radians a second)
	var/damping = 0.05 // Speed lost a second, as a part of it (SS14: air friction 0.2 x shuttle modifier 0.25)
	var/brake_factor = 1.5 // The brake uses thrust times this (SS14 BrakeCoefficient)

// Pilot input, held until set again. Each -1 to 1. forward: along the ship's own +y (its north); strafe: along its
// +x; turn > 0 turns counterclockwise; brake 0 to 1 thrusts against all motion and turning.
/datum/od_grid/proc/set_input(forward = 0, strafe = 0, turn = 0, brake = 0)

// Puts the pivot at x, y of the host, turned angle degrees. Velocity is set to 0 unless keep_velocity.
/datum/od_grid/proc/place(x, y, angle = 0, keep_velocity = 0)

/datum/od_grid/proc/set_velocity(vel_x = 0, vel_y = 0, angular_velocity = 0)

// The host turf under the centre of ship turf T now (null if off the host)
/datum/od_grid/proc/get_host_turf(turf/T)

// The ship turf over the centre of host turf T now (null if no ship turf there)
/datum/od_grid/proc/get_ship_turf(turf/T)

// Lands the ship (see above). FALSE, with no change, when a turf would land off the host.
/datum/od_grid/proc/release()

// Called when the pivot reaches an edge of the host
/datum/od_grid/proc/on_out_of_bounds()
