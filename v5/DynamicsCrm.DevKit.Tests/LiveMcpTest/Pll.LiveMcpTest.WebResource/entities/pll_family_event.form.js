'use strict';
/** @namespace LiveMcpTest */
// @ts-ignore
var LiveMcpTest;
(function (/** @type {any} */ LiveMcpTest) {
	'use strict';
	LiveMcpTest.FormFamily_Event = function(executionContext, defaultWebResourceName) {
		const form = {
			body: ["CreatedBy", "CreatedOn", "ModifiedBy", "ModifiedOn", "OwnerId", "pll_budget", "pll_code", "pll_debug_context", "pll_event_day", "pll_event_month", "pll_event_summary", "pll_event_type", "pll_family_branch_id", "pll_is_leap_month", "pll_is_lunar", "pll_lunar_date_text", "pll_memorial_photo", "pll_name", "pll_name1", "pll_next_solar_date", "pll_notes", "pll_origin_year", "pll_private_note", "pll_total_spent", "statecode", "statuscode", "subgrid_event_expenses"],
			bpf: [],
			dialog: [],
			grid: ["subgrid_event_expenses"],
			header: ["OwnerId", "pll_code", "pll_name", "statuscode"],
			navigation: [],
			quick: [],
			tab: ["tab_administrator___sec_admin_left", "tab_administrator___sec_admin_right", "tab_budget___sec_budget", "tab_budget___sec_expenses", "tab_files_notes___sec_files_notes"]
		};
		return devKit.LoadFormV2(executionContext, defaultWebResourceName, form);
	};
})(LiveMcpTest || (LiveMcpTest = /** @type {any} */ ({})));
/** @namespace OptionSet */
// @ts-ignore
var OptionSet;
(function (/** @type {any} */ OptionSet) {
	OptionSet.pll_family_event = {
		pll_event_type: { Birthday_Duong_lich: 987650000, Death_Anniversary_Am_lich: 987650001, Family_Gathering_Hop_mat: 987650002, Other_Memorial: 987650003 },
		statecode: { Active: 0, Inactive: 1 },
		statuscode: { Active: 1, Inactive: 2 },
		RollupState: { NotCalculated: 0, Calculated: 1, OverflowError: 2, OtherError: 3, RetryLimitExceeded: 4, HierarchicalRecursionLimitReached: 5, LoopDetected: 6 }
	};
})(OptionSet || (OptionSet = /** @type {any} */ ({})));