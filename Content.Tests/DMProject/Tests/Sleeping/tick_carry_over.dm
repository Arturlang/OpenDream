// IGNORE: DMTests.TickCarryOver runs this with opendream.tick_carry_over on
// A spawn(0) chain that never sleeps for a positive time: with the cvar on, its tick ends
// (world/Tick runs) while the chain still runs.
/var/carry_ticks = 0
/var/carry_first = -1
/var/carry_last = -1
/var/carry_left = 30

/world/Tick()
	carry_ticks++

/proc/carry_step()
	if(carry_first < 0)
		carry_first = carry_ticks
	carry_last = carry_ticks
	carry_left--
	var/k = 0
	for(var/i in 1 to 30000)
		k += i
	if(carry_left > 0)
		spawn(0) carry_step()

/proc/RunTest()
	carry_step()
	while(carry_left > 0)
		sleep(0)
	ASSERT(carry_last > carry_first)
