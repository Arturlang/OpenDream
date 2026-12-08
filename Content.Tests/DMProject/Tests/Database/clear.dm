// Clear() and an empty Add() leave no command. Execute() with no database is a "Bad database" runtime error in
// BYOND 516.1686, as Database/new_empty shows too.
/proc/RunTest()
	var/database/db = new("clear.db")

	var/database/query/query = new("invalid command text")
	query.Clear()

	// Add with no parameters does nothing
	query.Add()
	ASSERT(!query.Error())

	var/failed = FALSE
	try
		query.Execute()
	catch
		failed = TRUE
	ASSERT(failed)

	// With the database there is no command to run, and no error
	query.Execute(db)
	ASSERT(!query.Error())

	del(query)
	del(db)

	fdel("clear.db")
