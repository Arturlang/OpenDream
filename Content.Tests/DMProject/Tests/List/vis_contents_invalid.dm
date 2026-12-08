// vis_contents takes atoms; other values add nothing and give no error; a value that is not a list clears it.
// Values from BYOND 516.1686.
/obj/vci

/proc/RunTest()
	var/obj/vci/A = new
	var/obj/vci/B = new
	A.vis_contents += B
	ASSERT(A.vis_contents.len == 1)
	for(var/v in list("text", 1, 0, /obj, new /datum, icon(), list("x")))
		A.vis_contents += v
		A.vis_contents.Add(v)
	ASSERT(A.vis_contents.len == 1)
	A.vis_contents -= "text"
	ASSERT(A.vis_contents.len == 1)

	// A single atom (not in a list) clears the list and adds nothing
	A.vis_contents = B
	ASSERT(A.vis_contents.len == 0)
	A.vis_contents = list(B)
	ASSERT(A.vis_contents.len == 1)
	A.vis_contents = 5
	ASSERT(A.vis_contents.len == 0)

	// A mutable appearance's list takes atoms only (and images)
	var/mutable_appearance/M = new
	M.vis_contents += "text"
	M.vis_contents += 1
	M.vis_contents += null
	ASSERT(M.vis_contents.len == 0)
	M.vis_contents += B
	ASSERT(M.vis_contents.len == 1)
