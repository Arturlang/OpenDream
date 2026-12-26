// NOBYOND
/proc/RunTest()
	var/command = "sh -c \"exit 7\""
	if(world.system_type == MS_WINDOWS)
		command = "cmd /c exit 7"
	ASSERT(shell(command) == 7)
	ASSERT(run("") == FALSE)
	ASSERT(world.OpenPort(0) == TRUE)
	ASSERT(world.OpenPort(-1) == FALSE)
