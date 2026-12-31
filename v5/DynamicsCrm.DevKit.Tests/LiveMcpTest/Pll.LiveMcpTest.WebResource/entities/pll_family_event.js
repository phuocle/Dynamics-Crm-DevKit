//@ts-check
///<reference path="pll_family_event.d.ts" />
"use strict";

var formFamily_Event = (function () {
	"use strict";
	/** @type {LiveMcpTest.FormFamily_Event} */
	let form;
	/** @param {any} executionContext */
	async function onLoad(executionContext) {
		form = new LiveMcpTest.FormFamily_Event(executionContext);
		registerEvents();
		form.UiAddLoaded(UiAddLoaded);
	}
	function registerEvents() {
		if (form.ExecutionContext.IsInitialLoad()) {
			form.Body.pll_is_lunar.AddOnChange(pll_is_lunarOnChange);
		}
	}
	//BEGIN ON LOAD ========================================================
	/** @param {any} executionContext */
	async function UiAddLoaded(executionContext) {
		toggleLeapMonth();
	}
	//END ON LOAD ==========================================================
	//BEGIN ON CHANGE ======================================================
	function pll_is_lunarOnChange() {
		toggleLeapMonth();
	}
	//END ON CHANGE ========================================================
	//BEGIN PRE SEARCH =====================================================

	//END PRE SEARCH =======================================================
	//BEGIN OTHERS =========================================================
	function toggleLeapMonth() {
		const isLunar = Boolean(form.Body.pll_is_lunar.Value);
		form.Body.pll_is_leap_month.Visible = isLunar;
		if (!isLunar && form.Body.pll_is_leap_month.Value !== false) {
			form.Body.pll_is_leap_month.Value = false;
		}
	}
	//END OTHERS ===========================================================
	return {
		OnLoad: onLoad
	};
})();
