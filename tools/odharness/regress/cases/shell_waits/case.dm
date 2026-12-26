// tgstation starts its database program with shell() and expects the world to keep running. The quotes in the command
// have to survive.
var/ticks = 0

/proc/count_ticks()
	set waitfor = FALSE
	while(TRUE)
		ticks++
		sleep(world.tick_lag)

/proc/run_shell(name, command)
	var/result = shell(command)
	regress_log(name, isnull(result) ? "null" : result)

/proc/no_wait()
	set waitfor = FALSE
	. = "early"
	shell("cmd /c ping -n 2 127.0.0.1 > nul")
	regress_log("proc that nobody waits for", "ended")

/datum/runner/proc/go()
	shell("cmd /c ping -n 2 127.0.0.1 > nul")
	regress_log("proc of a deleted datum", "went on")

/proc/regress_run()
	count_ticks()
	sleep(2)
	regress_log("no arguments", shell())
	run_shell("null", null)
	run_shell("empty", "")
	run_shell("only spaces", "  ")
	run_shell("missing program", "nosuchprogramxyz a b")
	run_shell("cmd builtin with no cmd", "exit 5")
	run_shell("leading space", "  cmd /c exit 3")
	run_shell("exit code", "cmd /c exit 300")
	run_shell("exit code -1", "cmd /c exit -1")
	run_shell("missing program in cmd", "cmd /c nosuchprogramxyz 2> nul")
	run_shell("quoted program", "\"C:\\Windows\\System32\\cmd.exe\" /c \"exit 4\"")
	text2file("@exit /b 8", "a dir/eight.bat")
	run_shell("spaces in the path", "a dir\\eight.bat")
	var/start = ticks
	run_shell("2 seconds", "cmd /c ping -n 3 127.0.0.1 > nul")
	regress_log("world went on", ticks - start > 5)

	// The commands that /tg/'s world.shelleo() runs
	run_shell("quotes in quotes", "cmd /c \"echo \"Starting, do not close\" && echo \"second one\"\" > q.out 2> q.err")
	regress_log("its output", json_encode(file2text("q.out")))
	regress_log("its errors", json_encode(file2text("q.err")))
	run_shell("program left running", "cmd /c \"start /b ping -n 4 127.0.0.1\" > nul")

	regress_log("no wait", no_wait())
	var/datum/runner/runner = new
	spawn(0)
		runner.go()
	sleep(2)
	del(runner)
	sleep(20)
