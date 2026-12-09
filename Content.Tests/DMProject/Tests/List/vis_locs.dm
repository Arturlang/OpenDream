// vis_locs lists the atoms whose vis_contents hold the atom (TG-12: /tg/'s SSvis_overlays deletes a cached overlay
// with no vis_locs). vis_locs = null takes it out of all of them; a deleted atom leaves every vis_contents.
/obj/vl

/proc/RunTest()
	var/obj/vl/A = new
	var/obj/vl/B = new
	var/obj/vl/V = new
	ASSERT(length(V.vis_locs) == 0)
	A.vis_contents += V
	B.vis_contents += V
	ASSERT(length(V.vis_locs) == 2)
	ASSERT((A in V.vis_locs) && (B in V.vis_locs))
	ASSERT(V in A.vis_contents)
	var/list/copy = V.vis_locs.Copy()
	ASSERT(copy.len == 2)

	B.vis_contents -= V
	ASSERT(length(V.vis_locs) == 1 && V.vis_locs[1] == A)
	B.vis_contents += V
	B.vis_contents.Cut()
	ASSERT(length(V.vis_locs) == 1)
	B.vis_contents = list(V)
	ASSERT(length(V.vis_locs) == 2)

	V.vis_locs = null
	ASSERT(length(V.vis_locs) == 0)
	ASSERT(A.vis_contents.len == 0 && B.vis_contents.len == 0)

	// A deleted item leaves the lists; a deleted holder leaves vis_locs
	var/obj/vl/W = new
	A.vis_contents += V
	A.vis_contents += W
	B.vis_contents += W
	del(V)
	ASSERT(A.vis_contents.len == 1 && A.vis_contents[1] == W)
	del(B)
	ASSERT(length(W.vis_locs) == 1 && W.vis_locs[1] == A)
