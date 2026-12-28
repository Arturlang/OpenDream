// Many files that nothing in view uses (made by mkfiles.py), which the client downloads in the background (client case
// "rscfill"). The verbs show one of them, play a sound, or make an icon that isn't shown.
/world
	view = 3
	maxx = 7
	maxy = 7
	fps = 20

/turf
	icon = 'near.dmi'
	icon_state = "s0"

var/list/small = list(
	'a001.dmi', 'a002.dmi', 'a003.dmi', 'a004.dmi', 'a005.dmi', 'a006.dmi', 'a007.dmi', 'a008.dmi', 'a009.dmi', 'a010.dmi',
	'a011.dmi', 'a012.dmi', 'a013.dmi', 'a014.dmi', 'a015.dmi', 'a016.dmi', 'a017.dmi', 'a018.dmi', 'a019.dmi', 'a020.dmi',
	'a021.dmi', 'a022.dmi', 'a023.dmi', 'a024.dmi', 'a025.dmi', 'a026.dmi', 'a027.dmi', 'a028.dmi', 'a029.dmi', 'a030.dmi',
	'a031.dmi', 'a032.dmi', 'a033.dmi', 'a034.dmi', 'a035.dmi', 'a036.dmi', 'a037.dmi', 'a038.dmi', 'a039.dmi', 'a040.dmi',
	'a041.dmi', 'a042.dmi', 'a043.dmi', 'a044.dmi', 'a045.dmi', 'a046.dmi', 'a047.dmi', 'a048.dmi', 'a049.dmi', 'a050.dmi',
	'a051.dmi', 'a052.dmi', 'a053.dmi', 'a054.dmi', 'a055.dmi', 'a056.dmi', 'a057.dmi', 'a058.dmi', 'a059.dmi', 'a060.dmi',
	'a061.dmi', 'a062.dmi', 'a063.dmi', 'a064.dmi', 'a065.dmi', 'a066.dmi', 'a067.dmi', 'a068.dmi', 'a069.dmi', 'a070.dmi',
	'a071.dmi', 'a072.dmi', 'a073.dmi', 'a074.dmi', 'a075.dmi', 'a076.dmi', 'a077.dmi', 'a078.dmi', 'a079.dmi', 'a080.dmi',
	'a081.dmi', 'a082.dmi', 'a083.dmi', 'a084.dmi', 'a085.dmi', 'a086.dmi', 'a087.dmi', 'a088.dmi', 'a089.dmi', 'a090.dmi',
	'a091.dmi', 'a092.dmi', 'a093.dmi', 'a094.dmi', 'a095.dmi', 'a096.dmi', 'a097.dmi', 'a098.dmi', 'a099.dmi', 'a100.dmi',
	'a101.dmi', 'a102.dmi', 'a103.dmi', 'a104.dmi', 'a105.dmi', 'a106.dmi', 'a107.dmi', 'a108.dmi', 'a109.dmi', 'a110.dmi',
	'a111.dmi', 'a112.dmi', 'a113.dmi', 'a114.dmi', 'a115.dmi', 'a116.dmi', 'a117.dmi', 'a118.dmi', 'a119.dmi', 'a120.dmi',
	'a121.dmi', 'a122.dmi', 'a123.dmi', 'a124.dmi', 'a125.dmi', 'a126.dmi', 'a127.dmi', 'a128.dmi', 'a129.dmi', 'a130.dmi',
	'a131.dmi', 'a132.dmi', 'a133.dmi', 'a134.dmi', 'a135.dmi', 'a136.dmi', 'a137.dmi', 'a138.dmi', 'a139.dmi', 'a140.dmi',
	'a141.dmi', 'a142.dmi', 'a143.dmi', 'a144.dmi', 'a145.dmi', 'a146.dmi', 'a147.dmi', 'a148.dmi', 'a149.dmi', 'a150.dmi')
var/list/big = list('b01.dmi', 'b02.dmi', 'b03.dmi', 'b04.dmi', 'b05.dmi', 'b06.dmi',
	'b07.dmi', 'b08.dmi', 'b09.dmi', 'b10.dmi', 'b11.dmi', 'b12.dmi')
var/list/hidden = list()

/mob/Login()
	..()
	loc = locate(4, 4, 1)

/mob/verb/show_big(n as num)
	var/obj/O = new(locate(2, 2, 1))
	O.name = "big[n]"
	O.icon = big[n]
	O.icon_state = "s0"

/mob/verb/show_small(n as num)
	var/obj/O = new(locate(3, 2, 1))
	O.name = "small[n]"
	O.icon = small[n]
	O.icon_state = "s0"

/mob/verb/show_near(n as num)
	var/obj/O = new(locate(4, 6, 1))
	O.name = "near[n]"
	O.icon = 'near.dmi'
	O.icon_state = "s0"
	spawn(20)
		del(O)

/mob/verb/play_beep()
	src << sound('beep.wav')

/mob/verb/make_hidden()
	var/icon/I = icon('b01.dmi')
	I.Blend(rgb(40, 80, 120), ICON_ADD)
	var/obj/O = new
	O.icon = I
	O.icon_state = "s0"
	hidden += O

/client
	fps = 60
