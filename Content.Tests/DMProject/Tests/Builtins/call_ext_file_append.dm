// NOBYOND - needs rust_g. file_append creates missing folders and files and doesn't add a newline.
// It returns "" on success or the error text.

/proc/RunTest()
	var/path = "data/append_test/log.txt"
	fdel("data/append_test/")
	ASSERT(call_ext("rust_g", "file_append")("one\n", path) == "")
	ASSERT(file2text(path) == "one\n")
	ASSERT(call_ext("rust_g", "file_append")("two", path) == "")
	ASSERT(call_ext("rust_g", "file_append")(3, path) == "")
	ASSERT(file2text(path) == "one\ntwo3")
	// An earlier file(path) doesn't keep the old text after an append
	var/read = file(path)
	ASSERT(length(read) == 8)
	call_ext("rust_g", "file_append")("!", path)
	ASSERT(length(read) == 9)
	// Can't write to a folder
	ASSERT(length(call_ext("rust_g", "file_append")("x", "data/append_test")))
	fdel("data/append_test/")
