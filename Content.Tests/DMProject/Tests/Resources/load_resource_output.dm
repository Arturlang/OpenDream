// Outputting load_resource() shouldn't runtime on values that aren't files
/proc/RunTest()
	var/mob/nobody = new
	var/datum/thing = new
	var/datum/nothing

	nobody << load_resource("resource_hash_test.txt", 0)
	nobody << load_resource(null, 5, "no_such_file.ogg", -1)
	nobody << load_resource(sound(null), "", icon(), 0)
	thing << load_resource("resource_hash_test.txt", 0)
	nothing << load_resource("resource_hash_test.txt", 0)
	world << load_resource("resource_hash_test.txt", 10, "resource_hash_test.txt", -1)
	list(nobody, null, world) << load_resource("resource_hash_test.txt", 0)
