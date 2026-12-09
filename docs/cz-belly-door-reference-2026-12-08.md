# CZ 腹舱机型与超高资料核对（2026-12-08）

## 结论与使用边界

用户提供的《11月航班计附航线员(2).xls》有 121 条航班计划，包含航班号、日期范围、机型代码与换机备注，但没有单件货物可装载的长、宽、高或重量上限，也没有明确年份和起飞机场。航班号仅可辅助定位计划行，不能单独确定货好日实际机型。

南航[货物运输总条件](https://cargo.csair.com/tangb2gweb/transportation-conditions)说明：窄体机腹舱或宽体机散货舱单件不超过 120 kg 为宜；超过一般重量和尺寸的货物，需根据航线机型与始发、中转、目的站装卸设备确定可收运上限。因而本次只录入制造商公开的**前下舱门参考尺寸**（`LimitType=door`），不录入 `loadable`，不把舱门高度解释成 CZ 承诺的“超高可收”值，也不用于报价自动淘汰。

## 已录入的机型级参考

| 计划代码 | 对应机型 | 前下舱门参考宽 × 高 | 依据 |
| --- | --- | --- | --- |
| 773 | B777-300ER | 269 × 170 cm | [南航机型](https://csair.com/sg/en/tourguide/flight_service/cabin_layout/boyin/1d8l5fmj01j95.shtml)、[波音图纸](https://www.boeing.com/content/dam/boeing/boeingdotcom/commercial/airports/acaps/777_2lr_3er_f.pdf) |
| 78C / 78Z / 789 | B787-9 | 269 × 170 cm | [南航机型代码](https://www.britishairways.com/jba/cz/en/tourguide/faq/flight/en_gb_nanhangjidui.shtml)、[波音图纸](https://www.boeing.com/content/dam/boeing/v2/airports/acaps/787_Rev_P.pdf) |
| 359 / 350 | A350-900 | 291 × 176 cm | [南航机型](https://www.csair.com/sg/en/tourguide/flight_service/cabin_layout/)、[空客图纸](https://aircraft.airbus.com/sites/g/files/jlcbta126/files/2025-07/AC_A350_20250715.pdf)；图纸提示受飞机配置影响 |
| 33C / 33W | A330-300 | 270 × 170 cm | [南航机型](https://www.csair.com/sg/en/tourguide/flight_service/cabin_layout/)、[空客图纸](https://www.aircraft.airbus.com/sites/default/files/2025-12/AC_A330_20251201.pdf) |
| 确认为 A320-200 时 | A320-200 | 182 × 124 cm | [空客图纸](https://www.aircraft.airbus.com/sites/g/files/jlcbta126/files/2024-06/AC_A320_0624.pdf) |
| 确认为 A321neo 时 | A321NEO | 182 × 124 cm | [空客图纸](https://www.aircraft.airbus.com/sites/g/files/jlcbta126/files/2025-01/AC_A321_0624.pdf) |

A320/A321 的计划代码不能仅凭相近字样直接指向子型号，因此这两条规则没有绑定表格中的代码或航班号。其他窄体机代码（例如 73P、7M8、32R）也没有因此获得确定的单件超高上限。计划中的多机型行（例如 CZ303、CZ307、CZ325）必须按具体日期与最新排班复核；CZ303 的备注还写明不同时段的机型调整。

## 后续形成可执行限制所需资料

对具体货物采集包装后单件长宽高、重量、可否翻转、托盘或集装器类型、出运日期和完整航线。向 CZ 订舱或始发/中转/目的站取得对应航班与机型的**单件可装载上限及装载确认**，记录来源、适用航段、舱位和生效期后，才可新增 `LimitType=loadable` 规则并考虑自动筛选。机型替换时重新核对。
