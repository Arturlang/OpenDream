// A query with no rows: NextRow() is 0, GetRowData() has the columns with null, and it is not an error.
// Values from BYOND 516.1686.
/proc/RunTest()
	var/database/db = new("noentries.db")

	var/database/query/query = new("CREATE TABLE foobar (id int)")
	query.Execute(db)

	query.Add("SELECT * FROM foobar")
	query.Execute(db)
	ASSERT(!query.NextRow())

	var/list/row = query.GetRowData()
	ASSERT(length(row) == 1 && ("id" in row) && isnull(row["id"]))

	ASSERT(!query.Error())

	del(query)
	del(db)

	fdel("noentries.db")
