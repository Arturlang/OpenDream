// NOBYOND - needs rust_g. rust_g's file_write gives "" when it worked, else the error text
// (BYOND 516.1686 with Goonstation's rust_g.dll: "" and "failed to create whole tree").
// Goonstation's JSON assets (localasset.dm) treat any other result as a write error.

/proc/RunTest()
	var/path = "data/call_ext_file_write.txt"
	var/r = call_ext("rust_g", "file_write")("hello", path)
	ASSERT(r == "")
	ASSERT(file2text(path) == "hello")
	fdel(path)
