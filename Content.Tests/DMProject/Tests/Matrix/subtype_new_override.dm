// NSV13 matrixvector.dm: a /matrix subtype whose New() gives other args to ..().
// BYOND 516: the matrix takes the args of ..(), not those of new.
/matrix/vector/New(x=0,y=0,b=0,c=0,d=0,f=0)
	return ..(x,b,c,d,y,f)

/matrix/nonew

/proc/mstr(matrix/m)
	return "[m.a],[m.b],[m.c],[m.d],[m.e],[m.f]"

/proc/RunTest()
	var/matrix/vector/v = new /matrix/vector(3, 4)
	ASSERT(mstr(v) == "3,0,0,0,4,0")
	ASSERT(mstr(new /matrix/vector(0, 0)) == "0,0,0,0,0,0")
	ASSERT(mstr(new /matrix/vector) == "0,0,0,0,0,0")
	ASSERT(mstr(new /matrix/nonew(1, 2, 3, 4, 5, 6)) == "1,2,3,4,5,6")
	ASSERT(mstr(new /matrix(1, 2, 3, 4, 5, 6)) == "1,2,3,4,5,6")
	ASSERT(mstr(new /matrix) == "1,0,0,0,1,0")
	ASSERT(mstr(new /matrix(v)) == "3,0,0,0,4,0")
