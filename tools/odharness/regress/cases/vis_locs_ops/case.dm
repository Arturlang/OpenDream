// Goonstation: vis_locs |= x and += x threw, so burning barrels had no particles; vis_locs = null threw after the
// holder's appearance was set. Every operator on vis_locs and vis_contents, and what the other side reads after it.
/obj/v
/area/v

var/obj/v/A
var/obj/v/B
var/obj/v/C
var/obj/v/V
var/obj/v/W
var/turf/T
var/turf/U
var/turf/X
var/area/v/R
var/image/I
var/mutable_appearance/M
var/ret

/proc/vname(x)
	if(isnull(x))
		return "null"
	if(!istype(x, /atom) && !istype(x, /image))
		return "?"
	return x:tag || "?"

/proc/vnames(list/L)
	. = ""
	for(var/x in L)
		. += vname(x)

// BYOND sorts vis_locs by its own ids, so only what is in it counts here
/proc/vlocs(list/L)
	. = ""
	var/found = 0
	for(var/x in list(A, B, C, V, W, T, U, X, I, M))
		if(x && (x in L))
			. += vname(x)
			found++
	if(found != length(L))
		. += "([length(L)])"

/proc/vreset()
	for(var/x in list(A, B, C, V, W, I, M))
		if(x)
			del(x)
	T = locate(3, 3, 1)
	U = locate(5, 5, 1)
	X = locate(8, 8, 1)
	for(var/turf/t in list(T, U, X))
		t.vis_contents.Cut()
	T.tag = "T"
	U.tag = "U"
	X.tag = "X"
	A = new
	A.tag = "A"
	B = new
	B.tag = "B"
	C = new
	C.tag = "C"
	V = new
	V.tag = "V"
	W = new
	W.tag = "W"
	I = new
	I.tag = "I"
	M = new
	M.tag = "M"
	if(!R)
		R = new
		R.tag = "R"
		R.contents += X
	A.vis_contents += V
	B.vis_contents += V
	ret = null

/proc/vstate()
	. = ""
	for(var/x in list(A, B, C, V, W, T, U, X, I, M))
		if(!x)
			continue
		if(length(x:vis_contents))
			. += " [vname(x)]:[vnames(x:vis_contents)]"
		if(istype(x, /atom) && length(x:vis_locs))
			. += " [vname(x)]<[vlocs(x:vis_locs)]"
	if(!isnull(ret))
		. += " ret=[ret]"

/proc/vlog(name, err)
	if(err)
		text2file("[name]: [err]", "errors.txt")
	regress_log(name, "[err ? "threw" : "ok"][vstate()]")

#define VT(OP) vreset(); err = null; if(TRUE) { try { OP; } catch(var/exception/e) { err = "[e]"; } }; vlog(#OP, err)

/proc/regress_run()
	locs_ops()
	contents_ops()
	appearance_ops()

/proc/locs_ops()
	var/err
	VT(V.vis_locs += C)
	VT(V.vis_locs += A)
	VT(V.vis_locs += list(C, T))
	VT(V.vis_locs += list(A, C, C))
	VT(V.vis_locs += T)
	VT(V.vis_locs += V)
	VT(V.vis_locs += R)
	VT(V.vis_locs += I)
	VT(V.vis_locs += M)
	VT(V.vis_locs += null)
	VT(V.vis_locs += "text")
	VT(V.vis_locs += 5)
	VT(V.vis_locs += /obj/v)
	VT(V.vis_locs |= C)
	VT(V.vis_locs |= A)
	VT(V.vis_locs |= list(A, C, T))
	VT(V.vis_locs |= T)
	VT(V.vis_locs |= I)
	VT(V.vis_locs |= null)
	VT(ret = V.vis_locs.Add(C))
	VT(ret = V.vis_locs.Add(C, T))
	VT(ret = V.vis_locs.Add(list(C, T)))
	VT(ret = V.vis_locs.Add(A))
	VT(V.vis_locs -= A)
	VT(V.vis_locs -= C)
	VT(V.vis_locs -= list(A, B))
	VT(V.vis_locs -= null)
	VT(ret = V.vis_locs.Remove(A))
	VT(ret = V.vis_locs.Remove(C))
	VT(ret = V.vis_locs.Remove(A, B))
	VT(ret = V.vis_locs.Remove(list(A, B)))
	VT(ret = V.vis_locs.RemoveAll(A))
	VT(V.vis_locs &= A)
	VT(V.vis_locs &= list(B, C))
	VT(V.vis_locs ^= C)
	VT(V.vis_locs ^= list(A, C))
	VT(V.vis_locs = null)
	VT(V.vis_locs = list())
	VT(V.vis_locs = list(C))
	VT(V.vis_locs = list(B, C, T))
	VT(V.vis_locs = list(B, A))
	VT(V.vis_locs = C)
	VT(V.vis_locs = T)
	VT(V.vis_locs = R)
	VT(V.vis_locs = 5)
	VT(V.vis_locs = "text")
	VT(V.vis_locs = V.vis_locs)
	VT(V.vis_locs = A.vis_contents)
	VT(V.vis_locs.Cut())
	VT(V.vis_locs.Cut(2); ret = V.vis_locs.len; V.vis_locs.Cut())
	VT(V.vis_locs.Cut(1, 2); ret = V.vis_locs.len; V.vis_locs.Cut())
	VT(V.vis_locs[1] = C)
	VT(V.vis_locs[1] = null)
	VT(ret = isnull(V.vis_locs[3]))
	VT(ret = isnull(V.vis_locs[0]))
	VT(ret = isnull(V.vis_locs[-1]))
	VT(ret = isnull(V.vis_locs["a"]))
	VT(ret = isnull(V.vis_locs[A]))
	VT(V.vis_locs[A] = 1)
	VT(V.vis_locs[3] = C)
	VT(V.vis_locs.len = 0)
	VT(V.vis_locs.len = 1; ret = V.vis_locs.len; V.vis_locs.Cut())
	VT(V.vis_locs.len = 5)
	VT(V.vis_locs.Insert(1, C))
	VT(V.vis_locs.Swap(1, 2))
	VT(V.vis_locs.Splice(1, 3, C))
	VT(ret = vlocs(V.vis_locs + C))
	VT(ret = vnames(V.vis_locs - A))
	VT(ret = vlocs(V.vis_locs | list(A, C)))
	VT(ret = !!V.vis_locs.Find(B))
	VT(ret = V.vis_locs.type)
	VT(T.vis_locs += C)
	VT(T.vis_locs |= U)
	VT(T.vis_locs += T)
	VT(T.vis_locs += list(C, U); T.vis_locs -= C)
	VT(T.vis_locs += list(C, U); T.vis_locs = null)
	VT(T.vis_locs = list(C, U))
	VT(C.vis_contents += list(W, V); W.vis_locs = null)
	VT(for(var/x in V.vis_locs) V.vis_locs -= x)
	VT(var/list/L = V.vis_locs; V.vis_locs = null; ret = L.len)
	VT(V.vis_locs += C; del(C))
	VT(V.vis_locs += I; V.vis_locs -= I)
	VT(V.vis_locs += I; V.vis_locs = null)
	VT(V.vis_locs += I; del(I))
	VT(V.vis_locs += M; V.vis_locs -= M)
	VT(V.vis_locs += M; V.vis_locs = null)
	VT(V.vis_locs += M; del(M))
	VT(V.vis_contents += A)
	VT(A.vis_locs += V)
	VT(C.vis_contents += A; V.vis_contents += C)
	VT(C.vis_contents += A; C.vis_locs += V)
	VT(V.vis_contents += list(W, C, A))
	VT(V.vis_contents = list(W, B))
	VT(T.vis_contents += V; V.vis_contents += T)
	VT(V.vis_contents += T; T.vis_contents += V)
	VT(T.vis_contents += U; U.vis_contents += T)
	VT(I.vis_contents += V; V.vis_contents += I)
	VT(new /obj/v(W); W.contents += C; V.vis_locs = W)
	VT(ret = V.vis_locs.Insert(1, C))
	VT(ret = V.vis_locs.Insert(1, A))
	VT(ret = V.vis_locs.Insert(5, C))
	VT(V.vis_locs.Insert(0, C, T))
	VT(ret = V.vis_locs.Insert(1, list(C)))
	VT(V.vis_locs.Splice(1, 1, list(C)))
	VT(var/list/L = list(); L[C] = 1; V.vis_locs += L)
	VT(var/list/L = list(); L[C] = 1; V.vis_locs.Add(L))
	VT(V.vis_locs.len = 2)
	VT(V.vis_locs.len = 3)
	VT(V.vis_locs.Cut(4))

/proc/contents_ops()
	var/err
	VT(A.vis_contents += W)
	VT(A.vis_contents += V)
	VT(A.vis_contents += list(W, T))
	VT(A.vis_contents += list(V, W, W))
	VT(A.vis_contents += T)
	VT(A.vis_contents += A)
	VT(A.vis_contents += R)
	VT(A.vis_contents += I)
	VT(A.vis_contents += M)
	VT(A.vis_contents += null)
	VT(A.vis_contents |= W)
	VT(A.vis_contents |= V)
	VT(A.vis_contents |= list(V, W, T))
	VT(ret = A.vis_contents.Add(W, T))
	VT(ret = A.vis_contents.Add(V))
	VT(A.vis_contents -= V)
	VT(A.vis_contents -= W)
	VT(A.vis_contents -= list(V, W))
	VT(ret = A.vis_contents.Remove(V))
	VT(ret = A.vis_contents.Remove(W))
	VT(A.vis_contents &= W)
	VT(A.vis_contents &= list(V))
	VT(A.vis_contents ^= W)
	VT(A.vis_contents ^= list(V, W))
	VT(A.vis_contents = null)
	VT(A.vis_contents = list())
	VT(A.vis_contents = list(W, V, T))
	VT(A.vis_contents = W)
	VT(A.vis_contents = T)
	VT(A.vis_contents = 5)
	VT(A.vis_contents = A.vis_contents)
	VT(A.vis_contents = V.vis_locs)
	VT(A.vis_contents.Cut())
	VT(A.vis_contents += list(W, T); A.vis_contents.Cut(2, 3))
	VT(A.vis_contents += W; A.vis_contents.Cut(2))
	VT(A.vis_contents[1] = W)
	VT(A.vis_contents[1] = null)
	VT(ret = isnull(A.vis_contents[3]))
	VT(ret = isnull(A.vis_contents[0]))
	VT(ret = isnull(A.vis_contents[V]))
	VT(A.vis_contents[2] = W)
	VT(A.vis_contents.len = 0)
	VT(A.vis_contents.len = 5)
	VT(ret = A.vis_contents.Insert(1, W))
	VT(ret = A.vis_contents.Insert(0, W, T))
	VT(ret = A.vis_contents.Insert(1, list(W, T)))
	VT(A.vis_contents += W; ret = A.vis_contents.Insert(1, W))
	VT(ret = A.vis_contents.Insert(1, null))
	VT(ret = A.vis_contents.Insert(1, V, W))
	VT(ret = A.vis_contents.Insert(1, W, V))
	VT(ret = A.vis_contents.Insert(1, W, V, T))
	VT(A.vis_contents.Splice(1, 1, V, W, T))
	VT(var/list/L = list(); L[W] = 1; A.vis_contents += L)
	VT(var/list/L = list(); L[W] = 1; A.vis_contents |= L)
	VT(var/list/L = list(); L[W] = 1; A.vis_contents = L)
	VT(A.vis_contents &= null)
	VT(A.vis_contents.Cut(3))
	VT(A.vis_contents = list(new /obj/v); A.vis_contents = A.vis_contents)
	VT(V = null; A.vis_contents = B.vis_contents; B.vis_contents = null)
	VT(C.loc = X; A.vis_contents = R)
	VT(C.loc = T; A.vis_contents = T)
	VT(C.loc = T; V.vis_locs = T)
	VT(ret = A.vis_contents.Insert(4, W))
	VT(ret = A.vis_contents.Insert(1, A))
	VT(ret = A.vis_contents.Insert(1, I))
	VT(A.vis_contents += list(W, T); A.vis_contents.len = 2)
	VT(A.vis_contents += list(W, T); A.vis_contents.Swap(3, 1); A.vis_contents -= T)
	VT(A.vis_contents.Swap(1, 2))
	VT(A.vis_contents += W; A.vis_contents.Swap(1, 2))
	VT(A.vis_contents.Splice(1, 2, W))
	VT(A.vis_contents += W; A.vis_contents.Splice(2, 2, list(V, T)))
	VT(ret = vnames(A.vis_contents + W))
	VT(ret = vnames(A.vis_contents - V))
	VT(ret = vnames(A.vis_contents | list(V, W)))
	VT(A.vis_contents += list(W, T); ret = A.vis_contents.Find(T))
	VT(T.vis_contents += V)
	VT(T.vis_contents |= list(V, U, T))
	VT(T.vis_contents += V; V.vis_locs = null)
	VT(I.vis_contents += V)
	VT(I.vis_contents += V; V.vis_locs = null)
	VT(M.vis_contents += V)
	VT(M.vis_contents += V; V.vis_locs = null)
	VT(M.vis_contents += list(V, W); V.vis_locs -= M)
	VT(M.vis_contents += V; del(V))
	VT(M.vis_contents += V; M.vis_contents += V)
	VT(M.vis_contents += V; M.vis_contents = list(W))
	VT(I.vis_contents += I)
	VT(A.vis_contents += I; A.vis_contents -= I)
	VT(A.vis_contents += I; A.vis_contents += I)
	VT(A.vis_contents += list(I, W); A.vis_contents -= V)
	VT(A.vis_contents = list(I))
	VT(A.vis_contents = R)
	VT(R.contents += U; A.vis_contents += R)
	VT(W.contents += C; A.vis_contents = W)
	VT(A.vis_contents = M)
	VT(new /obj/v(W); A.vis_contents += W)
	VT(var/list/L = A.vis_contents.Copy(); L += W; ret = vnames(L))
	VT(A.vis_contents += W; for(var/x in A.vis_contents) A.vis_contents -= x)

/proc/appearance_ops()
	var/err
	VT(A.appearance = C)
	VT(A.appearance = C; V.vis_locs = null)
	VT(A.appearance = C; A.vis_contents -= V)
	VT(A.appearance = C; A.vis_contents = null)
	VT(A.appearance = C; A.vis_contents += W; A.vis_contents -= V)
	VT(C.appearance = A)
	VT(C.appearance = A; V.vis_locs = null)
	VT(C.appearance = A.appearance; C.vis_contents += W)
	VT(C.vis_contents += W; C.appearance = A)
	VT(A.appearance = M)
	VT(A.appearance = M; V.vis_locs = null)
	VT(M.appearance = A; C.appearance = M)
	VT(M.vis_contents += W; A.appearance = M)
	VT(M.vis_contents += W; A.appearance = M; V.vis_locs = null)
	VT(A.appearance = null)
	VT(T.vis_contents += V; T.appearance = C; V.vis_locs = null)
	VT(I.vis_contents += V; I.appearance = C)
	VT(I.appearance = A)
	VT(I.vis_contents += V; I.appearance = C; V.vis_locs = null)
	VT(I.vis_contents += V; I.appearance = A; I.vis_contents -= V)
	VT(I.vis_contents += V; var/image/J = image(I); ret = length(J.vis_contents))
	VT(I.vis_contents += V; var/mutable_appearance/N = new(I); ret = length(N.vis_contents))
	VT(M.vis_contents += V; var/mutable_appearance/N = new(M); ret = length(N.vis_contents))
	VT(M.vis_contents += V; M.appearance = C)
	VT(var/image/J = image(A); ret = length(J.vis_contents))
	VT(var/image/J = new(A); J.vis_contents += W; C.appearance = J; ret = vnames(J.vis_contents); del(J))
	VT(var/turf/N = new /turf(T); ret = length(N.vis_contents))
	VT(T.vis_contents += V; new /turf(T))
	VT(C.vis_contents += T; new /turf(T))
	VT(T.vis_contents += V; new /turf(T); V.vis_locs = null)
