// TGMC particle_holder/Destroy does QDEL_NULL(particles). When the holder had the only reference, clearing
// particles deleted them in the middle of the setter, the deletion cleared the owner again, and the setter then
// hit a null list: "Object reference not set to an instance of an object" on OD.
/obj/holder

/proc/regress_run()
	var/obj/holder/H = new(locate(1, 1, 1))
	H.particles = new /particles
	H.particles = null
	regress_log("cleared only reference", isnull(H.particles))

	var/particles/P = new
	H.particles = P
	H.particles = new /particles
	regress_log("replaced, old one kept", !isnull(P))
	H.particles = null

	// Two owners of one particles object, then delete it
	var/obj/holder/H2 = new(locate(2, 1, 1))
	P = new
	H.particles = P
	H2.particles = P
	del(P)
	regress_log("deleted shared, first owner", isnull(H.particles))
	regress_log("deleted shared, second owner", isnull(H2.particles))

	// Owner deleted while it holds the only reference
	var/obj/holder/H3 = new(locate(3, 1, 1))
	H3.particles = new /particles
	del(H3)
	regress_log("owner deleted", "ok")
