// Welcome to Inkitty! 🐈

VAR yarn = 3

A small cat is awaiting your next move.
-> cat

=== cat ===

+ (ps) [Pspspsps]
{ps > 3:
It arches its back and trots over towards you.
-> attracted
}
-> uninterested
+ {yarn > 0} [Throw a ball of yarn]
-> yarnthrow -> cat
* [Pet the cat] -> pet

= yarnthrow
You throw {!a|another|yet another} ball of yarn at the cat.
{not attracted: It looks disinterested.}
~ yarn--
{yarn == 0: You have run out of balls of yarn.}
->->

= uninterested
It stares into your soul. {!|You are nervous.|You begin to sweat.}
-> cat

= attracted
It looks at you, expectantly.
+ {yarn > 0} [Throw a ball of yarn]
-> yarnthrow -> attracted
* (averted) [Avert your gaze]
You avert your gaze. The cat nuzzles your arm.
-> attracted
* [Pet the cat] -> pet

= pet
{averted and RANDOM(0, 10) > 0.5: -> succeedpet}
-> failpet

= failpet
{not attracted: You walk over to the cat, but <>}
{attracted: You move your hand, but <>}
it dodges your attempt to pet it and crab walks away.
-> fail

= fail
You are distraught.
-> END

= succeedpet
You pet the soft fur of the cat.
It begins to purr.
Your heart fills with joy.
-> END
