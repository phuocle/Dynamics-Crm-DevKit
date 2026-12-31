//@ts-check
///<reference path="devkit.d.ts" />
declare namespace LiveMcpTest {
	namespace FormFamily_Event {
		interface Header extends DevKit.Controls.IHeader {
			/** Owner Id */
			OwnerId: DevKit.Controls.Lookup;
			/** Event Code */
			pll_code: DevKit.Controls.String;
			/** Event Name */
			pll_name: DevKit.Controls.String;
			/** Reason for the status of the Family Event */
			statuscode: DevKit.Controls.OptionSet;
		}
		interface tab_tab_administrator_Sections {
			/** System Info */
			sec_admin_left: DevKit.Controls.Section;
			/** Record Info */
			sec_admin_right: DevKit.Controls.Section;
		}
		interface tab_tab_budget_Sections {
			/** Budget */
			sec_budget: DevKit.Controls.Section;
			/** Event Expenses */
			sec_expenses: DevKit.Controls.Section;
		}
		interface tab_tab_files_notes_Sections {
			/** Files & Notes */
			sec_files_notes: DevKit.Controls.Section;
		}
		/** Administrator */
		interface tab_tab_administrator extends DevKit.Controls.ITab {
			Section: tab_tab_administrator_Sections;
		}
		/** Budget & Expenses */
		interface tab_tab_budget extends DevKit.Controls.ITab {
			Section: tab_tab_budget_Sections;
		}
		/** Files & Notes */
		interface tab_tab_files_notes extends DevKit.Controls.ITab {
			Section: tab_tab_files_notes_Sections;
		}
		interface Tabs {
			/** Administrator */
			tab_administrator: tab_tab_administrator;
			/** Budget & Expenses */
			tab_budget: tab_tab_budget;
			/** Files & Notes */
			tab_files_notes: tab_tab_files_notes;
		}
		interface Body {
			Tab: Tabs;
			/** Unique identifier of the user who created the record. */
			CreatedBy: DevKit.Controls.Lookup;
			/** Date and time when the record was created. */
			CreatedOn: DevKit.Controls.DateTime;
			/** Unique identifier of the user who modified the record. */
			ModifiedBy: DevKit.Controls.Lookup;
			/** Date and time when the record was modified. */
			ModifiedOn: DevKit.Controls.DateTime;
			/** Owner Id */
			OwnerId: DevKit.Controls.Lookup;
			/** Planned Budget */
			pll_budget: DevKit.Controls.Money;
			/** Event Code */
			pll_code: DevKit.Controls.String;
			/** Debug Context */
			pll_debug_context: DevKit.Controls.String;
			/** Event Day */
			pll_event_day: DevKit.Controls.Integer;
			/** Event Month */
			pll_event_month: DevKit.Controls.Integer;
			/** Event Summary */
			pll_event_summary: DevKit.Controls.String;
			/** Event Type */
			pll_event_type: DevKit.Controls.OptionSet;
			/** Family Branch */
			pll_family_branch_id: DevKit.Controls.Lookup;
			/** Lunar Leap Month */
			pll_is_leap_month: DevKit.Controls.Boolean;
			/** Is Lunar Calendar */
			pll_is_lunar: DevKit.Controls.Boolean;
			/** Lunar Date Text */
			pll_lunar_date_text: DevKit.Controls.String;
			/** Invitation / Memorial File */
			pll_memorial_photo: DevKit.Controls.File;
			/** Event Name */
			pll_name: DevKit.Controls.String;
			/** Event Name */
			pll_name1: DevKit.Controls.String;
			/** Next Solar Date */
			pll_next_solar_date: DevKit.Controls.DateOnly;
			/** Event Notes */
			pll_notes: DevKit.Controls.String;
			/** Origin Year */
			pll_origin_year: DevKit.Controls.Integer;
			/** Private Family Note */
			pll_private_note: DevKit.Controls.String;
			/** Total Spent */
			pll_total_spent: DevKit.Controls.Money;
			/** Status of the Family Event */
			statecode: DevKit.Controls.OptionSet;
			/** Reason for the status of the Family Event */
			statuscode: DevKit.Controls.OptionSet;
		}
		interface Grid {
			/** Event Expenses */
			subgrid_event_expenses: DevKit.Controls.Grid;
		}
	}
	export class FormFamily_Event extends DevKit.IForm {
		/**
		* Family Event [Main Form]
		* @param executionContext the execution context
		* @param defaultWebResourceName default resource name. E.g.: "devkit_/resources/Resource"
		*/
		constructor(executionContext: any, defaultWebResourceName?: string);
		/** The Body section of form Family_Event */
		Body: LiveMcpTest.FormFamily_Event.Body;
		/** The Header section of form Family_Event */
		Header: LiveMcpTest.FormFamily_Event.Header;
		/** The Grid of form Family_Event */
		Grid: LiveMcpTest.FormFamily_Event.Grid;
	}
}
declare namespace OptionSet {
	namespace pll_family_event {
		enum pll_event_type {
			/** Birthday_Duong_lich = 987650000*/
			Birthday_Duong_lich = 987650000,
			/** Death_Anniversary_Am_lich = 987650001*/
			Death_Anniversary_Am_lich = 987650001,
			/** Family_Gathering_Hop_mat = 987650002*/
			Family_Gathering_Hop_mat = 987650002,
			/** Other_Memorial = 987650003*/
			Other_Memorial = 987650003
		}
		enum statecode {
			/** Active = 0*/
			Active = 0,
			/** Inactive = 1*/
			Inactive = 1
		}
		enum statuscode {
			/** Active = 1*/
			Active = 1,
			/** Inactive = 2*/
			Inactive = 2
		}
		enum RollupState {
			/** NotCalculated = 0 - Attribute value is yet to be calculated */
			NotCalculated,
			/** Calculated = 1 - Attribute value has been calculated per the last update time in <AttributeSchemaName>_Date attribute */
			Calculated,
			/** OverflowError = 2 - Attribute value calculation lead to overflow error */
			OverflowError,
			/** OtherError = 3 - Attribute value calculation failed due to an internal error, next run of calculation job will likely fix it */
			OtherError,
			/** RetryLimitExceeded = 4 - Attribute value calculation failed because the maximum number of retry attempts to calculate the value were exceeded likely due to high number of concurrency and locking conflicts */
			RetryLimitExceeded,
			/** HierarchicalRecursionLimitReached = 5 - Attribute value calculation failed because maximum hierarchy depth limit for calculation was reached */
			HierarchicalRecursionLimitReached,
			/** LoopDetected = 6 - Attribute value calculation failed because a recursive loop was detected in the hierarchy of the record */
			LoopDetected
		}
	}
}