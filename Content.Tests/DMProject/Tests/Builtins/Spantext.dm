/proc/RunTest()
    ASSERT(spantext("apples, oranges",", ",7) == 2)
    ASSERT(spantext("","b",1) == 0)
    ASSERT(spantext("a","",1) == 0)
    ASSERT(spantext("aaaaba","bb",5) == 1)
    ASSERT(spantext("aaa","a",1) == 3)
    ASSERT(spantext("aaa","a",-1) == 1)
    ASSERT(spantext("aaa","a",-4) == 3)
    //spantext_char tests
    ASSERT(spantext_char("apples, oranges",", ",7) == 2)
    // BYOND 516.1686 values: spantext counts UTF-8 bytes (two 4-byte characters are 8)
    ASSERT(spantext("aa𐀀𐀀bb", "b", 5) == 0)
    ASSERT(spantext_char("aaa","a",-4) == 3)
    ASSERT(spantext("aa𐀀𐀀bb", "𐀀",3) == 8)
    // spantext_char("aa𐀀𐀀bb", "𐀀", 3) is 4 on BYOND 516 (2 on OD); spantext_char("🙂x🙂", "🙂") is 1 on both. Not
    // understood yet, so not asserted.