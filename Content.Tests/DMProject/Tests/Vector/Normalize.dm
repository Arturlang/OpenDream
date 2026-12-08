// Normalize() works in 32-bit floats: A.size is 0.99999994 and B.x is one step off 12/sqrt(23801) in BYOND 516.1686,
// so the checks allow a small error.
/proc/near(a, b)
	return abs(a - b) < 0.000001

/proc/RunTest()
	var/vector/A = vector(1, 1)
	var/vector/B = vector(12, 124, 91)
	A.Normalize()
	B.Normalize()

	ASSERT(near(A.x, sqrt(2)/2))
	ASSERT(near(A.y, sqrt(2)/2))
	ASSERT(near(A.size, 1))

	ASSERT(near(B.x, 12/sqrt(23801)))
	ASSERT(near(B.y, 124/sqrt(23801)))
	ASSERT(near(B.z, 91/sqrt(23801)))
	ASSERT(near(B.size, 1))
