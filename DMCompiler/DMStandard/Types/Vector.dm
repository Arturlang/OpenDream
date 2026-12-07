/vector
	var/const/type = /vector
	var/tmp/len = null as num|null
	var/tmp/size = null as num|null
	var/tmp/x = 0 as num
	var/tmp/y = 0 as num
	var/tmp/z = 0 as num

	proc/New(x, y, z)
	proc/Cross(vector/B)
	proc/Dot(vector/B)
	proc/Interpolate(vector/B, t)
	proc/Normalize()
	proc/Turn(angle)
