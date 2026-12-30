/world
	var/list/contents = null
	var/list/vars

	var/log = null

	var/area = /area as /area
	var/turf = /turf as /turf
	var/mob = /mob as /mob

	var/name = "OpenDream World"
	var/time
	var/timezone = 0
	var/timeofday
	var/realtime
	var/tick_lag = 1
	var/cpu = 0
	var/fps = 10
	var/tick_usage
	var/loop_checks = 0

	var/maxx = null as num|null
	var/maxy = null as num|null
	var/maxz = null as num|null
	var/icon_size = 32 as num
	var/view = 5 as text|num
	var/movement_mode = LEGACY_MOVEMENT_MODE

	var/byond_version = DM_VERSION
	var/byond_build = DM_BUILD

	var/version = 0 as num|opendream_unsupported //only used to notify users on the hub - unsupported due to no hub

	var/address
	var/port = 0 as opendream_compiletimereadonly
	var/internet_address = "127.0.0.1"
	var/url
	var/visibility = 0 as num //used to control server appearing on the hub - this will have to use ServerStatusCode.Offline/Online
	var/status = null as text|null //used to display a message appearing under the server on the hub - this will have to use the server desc on the hub
	var/process
	var/list/params = null

	var/sleep_offline = 0

	var/const/system_type as opendream_noconstfold

	var/map_cpu = 0
	var/hub = "" as text|opendream_unsupported //used to mark a game as unique on the hub - unsupported due to no hub
	var/hub_password = "" as text|opendream_unsupported //authentication for above - unsupported due to no hub
	var/reachable as opendream_compiletimereadonly
	var/game_state = 0 as num|opendream_unsupported //used to display server joinability on the hub - does not actually affect joining - unsupported due to no hub
	var/host = "" as text|opendream_unsupported //contains the key of the world's host - unsupported as OD server does not run as a user
	var/map_format = TOPDOWN_MAP
	var/cache_lifespan = 30 as num|opendream_unsupported //used to control cache expiry in RSC - unsupported due to no RSC
	var/executor = "" as text|opendream_unsupported // DMCGI nonsense - there will be no ODCGI
	
	// An OpenDream read-only var that tells you what port Topic() is listening on
	// Remove OPENDREAM_TOPIC_PORT_EXISTS if this is ever removed
	var/const/opendream_topic_port as opendream_noconstfold

	// OpenDream only and read-only. The server's version, like "0.13.0".
	// OPENDREAM_VERSION is the compiler's version.
	var/const/opendream_version as opendream_noconstfold
	
	proc/New()
	proc/Del()

	proc/Profile(command, type, format)
	proc/GetConfig(config_set,param)
	proc/SetConfig(config_set,param,value)
	proc/OpenPort(port)
	proc/IsSubscribed(player, type)
		set opendream_unsupported = "OpenDream does not have a premium tier"
	// BYOND reads the host's "ban" file here; OpenDream has none: null, not banned
	proc/IsBanned(key,address,computer_id,type)
		return null

	// OpenDream only (auth.mode 3). Return the user's stored password hash, or null if they have no account. May sleep.
	proc/od_login_hash(key, address, computer_id)
		return null

	// OpenDream only (auth.mode 3). Decides if a player may join, called before IsBanned() and client/New(). May sleep.
	// Return null or 0 to refuse, 1 to let them in under the name they typed, or text to use as their key instead.
	// A list can have a "key" and a "token" for the next login, or a "message" to refuse with.
	// Add "retry" = 1 to the message if you couldn't check the login, so the player keeps their token.
	proc/od_login(datum/od_login/login)
		return login.password_ok

	proc/Error(exception)

	proc/Reboot()

	proc/Repop()

	proc/Export(Addr, File, Persist, Clients)
	proc/Import()
	proc/Topic(T,Addr,Master,Keys)

	proc/Tick()
		
	proc/SetScores()
		set opendream_unsupported = "OpenDream does not support hub scores"

	proc/GetScores()
		set opendream_unsupported = "OpenDream does not support hub scores"

	proc/GetMedal()
		set opendream_unsupported = "OpenDream does not support hub medals"

	proc/SetMedal()
		set opendream_unsupported = "OpenDream does not support hub medals"

	proc/ClearMedal()
		set opendream_unsupported = "OpenDream does not support hub medals"

	proc/AddCredits(player, credits, note)
		set opendream_unsupported = "OpenDream does not support hub credits"
		return 0

	proc/GetCredits(player)
		set opendream_unsupported = "OpenDream does not support hub credits"
		return null

	proc/PayCredits(player, credits, note)
		set opendream_unsupported = "OpenDream does not support hub credits"
		return 0

	proc/ODHotReloadInterface()

	proc/ODHotReloadResource(var/file_name)
