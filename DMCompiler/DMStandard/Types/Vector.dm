/vector
	var/const/type = /vector
	var/len = null as num|null
	var/size = null as num|null
	var/x = 0 as num
	var/y = 0 as num
	var/z = 0 as num

	proc/New(x, y, z)
	proc/Cross(vector/B)
	proc/Dot(vector/B)
	proc/Interpolate(vector/B, t)
	proc/Normalize()
	proc/Turn(angle)
