# Tarian fix backlog

| Priority | Area | Status | In-game acceptance check |
| --- | --- | --- | --- |
| High | Cockpit turnaround timer | Renderer fix awaiting in-game test | Check standby, a running countdown, and a hold or clearance on single- and multi-screen cockpits. Switch pages during the countdown. |
| High | Turnaround after leaving the cockpit | Awaiting in-game test | Start turnaround, step out, watch the berth indicator and turnaround menu progress, then re-enter the seat. Verify the job clears when the ship disconnects. |
| High | Colony Energy contract output | Awaiting in-game test | Check that a sunlit solar station with no load shows live and full-capacity kW and advances toward 5 kWh. Shade the panel and verify progress slows or pauses. |
| High | Generator failure repair missions | Awaiting in-game test | Trigger a generator failure. Confirm the named colony generator takes damage, accept the repair contract, weld that generator, and check it pays out once. |
| High | Construction treasury shortfall | Awaiting in-game test | Accept a core infrastructure contract with insufficient treasury credits. Confirm the board shows the shortfall grant, cancellation returns it, and completion pays the whole reward once. |
| Normal | Colony scan range and large grids | Awaiting in-game test | Scan near Tarian Command and check the tagged smelter registers as a refinery on its 6,955-block grid. Check a stationary colony grid between 250 m and 500 m of the Town Hall. |
| Normal | Completion notifications | Awaiting in-game test | Finish a queued skill rank and a colony contract. Check that each appears once in the game's notification HUD. |
| Normal | Engineering treasury income | Awaiting in-game test | Watch the commissioned colony treasury accrue 1 CR every two simulation seconds and verify it persists after saving. |
| Normal | Colony trade and production milestone | Awaiting in-game test | Bring a farm, generator, smelter and shop online. Check for regional orders and economy income after a period, and compare tagged recipe times with an ordinary smelter. |
| Normal | GDP-based colony ranks | Awaiting in-game test | Run an established colony through accounting periods. Verify GDP tracks local output and trade, and crossing a rank threshold increases factory bonuses and notifies the player. |
| High | Financed shipyard progression | 0.1.132 fix awaiting in-game test | Confirm the yard shows the skill requirement, then commission a financed order with Shipyard Engineering I. Check that the payment receipt and both progress bars update as components arrive and welding starts. |
| Normal | Mining orders and shared smelting | Awaiting in-game test | Commission a ship with an ore shortfall. Check that mining vessels receive the order and that compatible tagged smelters share an ingot batch. |
| Normal | Ship drill radius overlay | Awaiting in-game test | Use Numpad8 in a mining ship. Verify mining and cutting outlines follow the drills as the ship moves, and disappear when toggled off or leaving the seat. |

For new reports, record the affected build, what happened, and the test that would confirm the fix.
