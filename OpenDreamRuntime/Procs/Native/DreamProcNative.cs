using OpenDreamRuntime.Objects;

namespace OpenDreamRuntime.Procs.Native;

internal static class DreamProcNative {
    public static void SetupNativeProcs(DreamObjectTree objectTree) {
        SetDefaultDel(objectTree.Datum);
        SetDefaultDel(objectTree.Client);
        SetDefaultDel(objectTree.World);

        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_alert);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ascii2text);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_block);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_bounds_dist);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ceil);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ckey);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ckeyEx);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_clamp);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_cmptext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_cmptextEx);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_copytext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_copytext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_CRASH);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_close);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_columns);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_connect);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_error_msg);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_execute);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_is_connected);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_savefile_convert);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_new_con);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_new_query);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_next_row);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_quote);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_row_count);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc__dm_db_rows_affected);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_fcopy);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_fcopy_rsc);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_load_resource);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_fdel);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_fexists);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_file);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_file2text);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_filter);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findtext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findtext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findtextEx);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findtextEx_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findlasttext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findlasttext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findlasttextEx);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_findlasttextEx_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_flick);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_flist);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_floor);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_fract);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ftime);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_generator);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_get_step_to);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_get_steps_to);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_get_step_away);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_hascall);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_hearers);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_html_decode);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_html_encode);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_icon_states);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_image);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isarea);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isfile);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isicon);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isinf);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_islist);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isloc);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ismob);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isobj);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ismovable);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isnan);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isnull);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_jointext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_get_dist);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_set_blocker);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_take_blocker);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_gc_heap);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_gc_stats);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_proc_profile);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_level_place);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_level_bounds);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_grid_stats);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_get_step_world);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_step_dir);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_key_turned);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_drift);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_drift_stop);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_drift_info);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_new_ship_level);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_set_light);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_anim);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_plane);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_lumcount);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_tile);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_hide);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_force);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_sight_rays);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_sight_picture_choice);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_sight_plane);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_zerog_walk_choice);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_zerog_walk);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_shuttle_camera);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_token_hash);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_totals);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_types);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_mark);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_unmark);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_marks);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_growth);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_list_holders);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_list_makers);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_sleeping_procs);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_proc_times);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_client_stats);
        objectTree.SetGlobalNativeProc(DreamProcNativeMemory.NativeProc_od_memory_report);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_login_new_hash);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc___od_login_new_token);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_grav_walk_choice);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_grav_walk);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_zopen);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_zlink);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_od_light_cone);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_locate_world);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_get_offset_world);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isnum);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ispath);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_istext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_isturf);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_json_decode);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_json_encode);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_length_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_lerp);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_list2params);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_load_ext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_lowertext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_matrix);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_max);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_md5);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_min);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_noise_hash);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_nonspantext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_nonspantext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_num2text);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ohearers);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_orange);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_oview);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_oviewers);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_params2list);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_pixloc);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_rand);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_rand_seed);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_range);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_ref);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_refcount);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_regex);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_replacetext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_replacetext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_replacetextEx);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_replacetextEx_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_rgb2num);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_roll);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_round);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_run);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_sha1);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_shell);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_shutdown);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_sign);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_sleep);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_sorttext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_sorttextEx);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_sound);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_spantext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_spantext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_splicetext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_splicetext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_splittext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_splittext_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_stat);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_statpanel);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_text2ascii);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_text2ascii_char);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_text2file);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_text2num);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_text2path);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_time2text);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_trimtext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_trunc);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_turn);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_typesof);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_uppertext);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_url_decode);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_url_encode);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_values_cut_over);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_values_cut_under);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_values_dot);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_values_product);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_values_sum);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_vector);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_view);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_viewers);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_walk);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_walk_away);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_walk_rand);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_walk_towards);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_walk_to);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_winclone);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_winexists);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_winget);
        objectTree.SetGlobalNativeProc(DreamProcNativeRoot.NativeProc_winset);

        objectTree.SetNativeProc(objectTree.Client, DreamProcNativeClient.NativeProc_SoundQuery);
        objectTree.SetNativeProc(objectTree.Client, DreamProcNativeClient.NativeProc_Export);
        objectTree.SetNativeProc(objectTree.Client, DreamProcNativeClient.NativeProc_MeasureText);  // async: answered by the client

        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Add);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Copy);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Cut);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Find);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Insert);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Join);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Remove);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_RemoveAll);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Splice);
        objectTree.SetNativeProc(objectTree.List, DreamProcNativeList.NativeProc_Swap);

        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Add);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Copy);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Cut);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Find);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Insert);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Join);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Remove);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_RemoveAll);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Splice);
        objectTree.SetNativeProc(objectTree.AssocList, DreamProcNativeList.NativeProc_Swap);

        SetOverridableNativeProc(objectTree, objectTree.Matrix, DreamProcNativeMatrix.NativeProc_New);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Add);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Interpolate);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Invert);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Multiply);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Scale);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Subtract);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Translate);
        objectTree.SetNativeProc(objectTree.Matrix, DreamProcNativeMatrix.NativeProc_Turn);

        objectTree.SetNativeProc(objectTree.Regex, DreamProcNativeRegex.NativeProc_Find);
        objectTree.SetNativeProc(objectTree.Regex, DreamProcNativeRegex.NativeProc_FindChar);
        objectTree.SetNativeProc(objectTree.Regex, DreamProcNativeRegex.NativeProc_Replace);
        objectTree.SetNativeProc(objectTree.Regex, DreamProcNativeRegex.NativeProc_ReplaceChar);

        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Width);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Height);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Insert);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Blend);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Crop);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_DrawBox);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Flip);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_GetPixel);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_MapColors);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Scale);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_SetIntensity);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Shift);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_SwapColor);
        objectTree.SetNativeProc(objectTree.Icon, DreamProcNativeIcon.NativeProc_Turn);

        objectTree.SetNativeProc(objectTree.Savefile, DreamProcNativeSavefile.NativeProc_ExportText);
        objectTree.SetNativeProc(objectTree.Savefile, DreamProcNativeSavefile.NativeProc_ImportText);
        objectTree.SetNativeProc(objectTree.Savefile, DreamProcNativeSavefile.NativeProc_Flush);
        SetOverridableNativeProc(objectTree, objectTree.Datum, DreamProcNativeSavefile.NativeProc_DatumRead);
        SetOverridableNativeProc(objectTree, objectTree.Datum, DreamProcNativeSavefile.NativeProc_DatumWrite);
        objectTree.SetNativeProc(objectTree.Savefile, DreamProcNativeSavefile.NativeProc_Lock);
        objectTree.SetNativeProc(objectTree.Savefile, DreamProcNativeSavefile.NativeProc_Unlock);

        objectTree.SetNativeProc(objectTree.Vector, DreamProcNativeVector.NativeProc_Cross);
        objectTree.SetNativeProc(objectTree.Vector, DreamProcNativeVector.NativeProc_Dot);
        objectTree.SetNativeProc(objectTree.Vector, DreamProcNativeVector.NativeProc_Interpolate);
        objectTree.SetNativeProc(objectTree.Vector, DreamProcNativeVector.NativeProc_Normalize);
        objectTree.SetNativeProc(objectTree.Vector, DreamProcNativeVector.NativeProc_Turn);

        objectTree.SetNativeProc(objectTree.World, DreamProcNativeWorld.NativeProc_Export);
        objectTree.SetNativeProc(objectTree.World, DreamProcNativeWorld.NativeProc_GetConfig);
        objectTree.SetNativeProc(objectTree.World, DreamProcNativeWorld.NativeProc_OpenPort);
        objectTree.SetNativeProc(objectTree.World, DreamProcNativeWorld.NativeProc_Profile);
        objectTree.SetNativeProc(objectTree.World, DreamProcNativeWorld.NativeProc_SetConfig);
        objectTree.SetNativeProc(objectTree.World, DreamProcNativeWorld.NativeProc_ODHotReloadInterface);
        objectTree.SetNativeProc(objectTree.World, DreamProcNativeWorld.NativeProc_ODHotReloadResource);

        objectTree.SetNativeProc(objectTree.Database, DreamProcNativeDatabase.NativeProc_Close);
        objectTree.SetNativeProc(objectTree.Database, DreamProcNativeDatabase.NativeProc_Error);
        objectTree.SetNativeProc(objectTree.Database, DreamProcNativeDatabase.NativeProc_ErrorMsg);
        objectTree.SetNativeProc(objectTree.Database, DreamProcNativeDatabase.NativeProc_Open);

        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_Add);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_Clear);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_Close);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_Columns);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_Error);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_ErrorMsg);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_Execute);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_GetColumn);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_GetRowData);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_NextRow);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_Reset);
        objectTree.SetNativeProc(objectTree.DatabaseQuery, DreamProcNativeDatabaseQuery.NativeProc_RowsAffected);

        objectTree.SetNativeProc(objectTree.Generator, DreamProcNativeGenerator.NativeProc_Rand);

        if (objectTree.OdGrid is { } odGrid) {
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_set_input);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_place);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_set_velocity);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_climb);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_change_host);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_get_host_turf);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_get_ship_turf);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_release);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_can_dock);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_dock);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_undock);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_dock_blocked);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_attach);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_detach);
            SetOverridableNativeProc(objectTree, odGrid, DreamProcNativeGrid.NativeProc_use_level);
        }

        SetOverridableNativeProc(objectTree, objectTree.World, DreamProcNativeWorld.NativeProc_Error);
        SetOverridableNativeProc(objectTree, objectTree.World, DreamProcNativeWorld.NativeProc_Reboot);
    }

    /// <summary>
    /// Sets a native proc that can be overriden by DM code. It takes the place of the type's own (DM) proc, both for
    /// the type and as the parent (..()) of every override of it.
    /// </summary>
    private static void SetOverridableNativeProc(DreamObjectTree objectTree, TreeEntry type, NativeProc.HandlerFn func) {
        var nativeProc = objectTree.CreateNativeProc(type, func);
        var definition = type.ObjectDefinition;
        if (!definition.Procs.TryGetValue(nativeProc.Name, out var originalId)) {
            // The type had no proc of its own: overrides in its subtypes call the inherited one with ..()
            definition.TryGetProc(nativeProc.Name, out var inherited);
            definition.SetProcDefinition(nativeProc.Name, nativeProc.Id, replace: true);
            if (inherited == null)
                return;

            foreach (var proc in objectTree.Procs) {
                if (proc.SuperProc == inherited && proc.OwningType != type && proc.OwningType.ObjectDefinition.IsSubtypeOf(type))
                    proc.SuperProc = nativeProc;
            }

            return;
        }

        var original = objectTree.Procs[originalId];
        definition.SetProcDefinition(nativeProc.Name, nativeProc.Id, replace: true);
        foreach (var proc in objectTree.Procs) {
            if (proc.SuperProc == original)
                proc.SuperProc = nativeProc;
        }
    }

    private static void SetDefaultDel(TreeEntry type) {
        var proc = type.ObjectDefinition.GetProc("Del");
        while (proc.SuperProc != null) // The game can override it on this type
            proc = proc.SuperProc;

        if (proc is DMProc defaultDel)
            defaultDel.IsDefaultDel = true;
    }
}
