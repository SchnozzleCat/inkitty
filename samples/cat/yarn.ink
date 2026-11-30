// This is an included file, meow.

VAR yarn = 3

= yarnthrow(-> goto)
{yarn <= 0: -> DONE}
+ [Throw a ball of yarn]
You throw {a|another|yet another} ball of yarn at the cat.
{not cat.attracted: It looks disinterested.}
~ yarn--
{yarn == 0: You have run out of balls of yarn.}
-> goto
