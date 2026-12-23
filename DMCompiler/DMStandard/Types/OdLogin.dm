// OpenDream only (#ifdef OPENDREAM): a player who logs in, for world.od_login(). With auth.mode 3 in the server's config.
// The password is not here, and no DM code can get it: the player's client sends a value made from it, and the server
// compares that with the hash from world.od_login_hash(). See docs/password-login.md.
/datum/od_login
	// The user name as typed
	var/key
	var/address
	var/computer_id
	// 1: the password fits the hash. 0: it does not, there is no account, or this is a login with a token.
	var/password_ok = 0
	// 1: the hash was made with other costs than a new one now: store login.new_hash()
	var/hash_is_old = 0
	// A token that od_login() gave at an earlier login, null for a login with a password. The game must check it.
	var/token
	var/__id

	// The hash of the password in this login, to store for this key. Null for a wrong password and for a token. For a
	// key with no account (od_login_hash() gave null) it is the first password. Sleeps.
	proc/new_hash()
		return __od_login_new_hash(__id)

	// A random token, to give back in list("key" = ..., "token" = ...). Store od_token_hash(token), not the token.
	proc/new_token()
		return __od_login_new_token()
