// OpenDream only. A login attempt with auth.mode 3, passed to world.od_login(). See docs/password-login.md.
/datum/od_login
	// The user name as the player typed it
	var/key
	var/address
	var/computer_id
	// Whether the password matched the hash from world.od_login_hash(). Always 0 when logging in with a token.
	var/password_ok = 0
	// The hash uses outdated settings, you should replace it with new_hash()
	var/hash_is_old = 0
	// The token from an earlier login if the player didn't type a password. It's up to the game to check it.
	var/token
	var/__id

	// Hashes the password for you to store, returns null if it was wrong or a token was used. Sleeps.
	proc/new_hash()
		return __od_login_new_hash(__id)

	// Creates a random token that od_login() can return. Only store its od_token_hash(), never the token itself.
	proc/new_token()
		return __od_login_new_token()
