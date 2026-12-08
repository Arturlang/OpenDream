// T80: dir and verbs on "x.appearance = y". Values from BYOND 516.
// An atom or an /image keeps its dir, except when y is a /mutable_appearance object.
// A /mutable_appearance always takes the dir of y.

/obj/aad_a

/mob/aad_m

/proc/RunTest()
	var/mob/aad_m/O = new
	O.dir = WEST
	var/mutable_appearance/M = new
	M.dir = EAST
	var/image/I = image(null, null, null, null, EAST)

	// atom target
	var/obj/aad_a/A = new
	A.dir = NORTH
	A.appearance = M
	ASSERT(A.dir == EAST)
	A.dir = NORTH
	A.appearance = new /mutable_appearance
	ASSERT(A.dir == SOUTH)
	A.dir = NORTH
	A.appearance = O
	ASSERT(A.dir == NORTH)
	A.appearance = O.appearance
	ASSERT(A.dir == NORTH)
	A.appearance = I
	ASSERT(A.dir == NORTH)
	A.appearance = I.appearance
	ASSERT(A.dir == NORTH)
	A.appearance = M.appearance
	ASSERT(A.dir == NORTH)

	// mob target
	var/mob/aad_m/O3 = new
	O3.dir = NORTH
	O3.appearance = M
	ASSERT(O3.dir == EAST)

	// image target
	var/image/I1 = image(null, null, null, null, NORTH)
	I1.appearance = M
	ASSERT(I1.dir == EAST)
	I1.dir = NORTH
	I1.appearance = O
	ASSERT(I1.dir == NORTH)
	I1.appearance = I
	ASSERT(I1.dir == NORTH)
	I1.appearance = O.appearance
	ASSERT(I1.dir == NORTH)

	// mutable appearance target
	var/mutable_appearance/M1 = new
	M1.dir = NORTH
	M1.appearance = O
	ASSERT(M1.dir == WEST)
	M1.dir = NORTH
	M1.appearance = I
	ASSERT(M1.dir == EAST)
	M1.dir = NORTH
	M1.appearance = I.appearance
	ASSERT(M1.dir == EAST)
	M1.dir = NORTH
	M1.appearance = M
	ASSERT(M1.dir == EAST)

	// new() from an atom or an image takes its dir
	var/mutable_appearance/M3 = new(O)
	ASSERT(M3.dir == WEST)
	var/mutable_appearance/M4 = new(I)
	ASSERT(M4.dir == EAST)

	// TGMC's after_image: a mutable appearance from the owner, setDir, then given to the obj
	var/obj/aad_a/G = new
	var/mutable_appearance/AI = new
	AI.appearance = O.appearance
	ASSERT(AI.dir == WEST)
	AI.dir = O.dir
	G.appearance = AI
	ASSERT(G.dir == WEST)
	// verbs follow the same rule: regress case appearance_verbs (no verb system in these tests)
