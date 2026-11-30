// Welcome to Inkitty! 🐈

INCLUDE yarn.ink

A small cat is awaiting your next move.
-> cat

=== cat ===

<- yarnthrow(-> cat)
<- attemptpet
+ (ps) [Pspspsps]

- 
{ps <= 3:
It stares into your soul. {!|You are nervous.|You begin to sweat.}
-> cat
}

- (attracted)
It arches its back and trots over towards you.
- (opts)
It looks at you, expectantly.
<- yarnthrow(-> opts)
<- attemptpet
* (averted) [Avert your gaze]
You avert your gaze. The cat nuzzles your arm.
-> opts

= attemptpet
+ [Pet the cat]
{averted and RANDOM(0, 10) > 0.5: -> succeedpet}
{not attracted: You walk over to the cat, but <>}
{attracted: You move your hand, but <>}
it dodges your attempt to pet it and crab walks away.
You are distraught.
-> END

= succeedpet
You pet the soft fur of the cat.
It begins to purr.
Your heart fills with joy.
-> END