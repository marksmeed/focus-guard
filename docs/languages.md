# Languages of the Windows app

FocusCollie speaks English, German, Spanish, French, Italian, Polish and Turkish. It follows the language of Windows, and a parent can choose another one in Settings.

The phone app keeps its own words: see "Languages" in [phone-link.md](phone-link.md). The website has `website/words/`.

## How it works

The code only knows English. The rules, the saved files, the history and the messages between the programs are all in English, so what is blocked never depends on a language. A text is put in the reader's language at the last moment, where it is shown:

- On windows by `Shown.cs`, in the tray and in Setup. Its `Label`, `Button` and the rest take the place of the ones from Windows, so there is nothing to call. Text that is drawn goes through its `TextRenderer`.
- Anywhere else by `Words.Tr(text)`, such as the page shown in place of a blocked website.

`Words` looks for the whole text, then for the sentence it was made from ("Outside {0} time") and the words for what is in it, then for each sentence by itself. What it doesn't find stays in English. Days and dates are written in English too, and turned into the language when shown. So old history shows in a new language as well.

What a person wrote, such as homework, can go through `Words.Theirs(text)`, so that it is never taken for one of our own words.

## Adding or changing a text

Every new or changed English text needs its words in all six files in `src/FocusGuard.Core/Words/` (for Setup, `src/FocusGuard.Setup/Words/`). The English is on one line and the same in the other language under it, after `= `:

```
{0} was closed. {1}.
= {0} wurde geschlossen. {1}.
```

- One sentence at a time, also when the code has several together. `\n` is a new line.
- `{0}`, `{1}` are the values, counted from the start of the sentence. They can change places.
- `{0?app|apps}` chooses by the number in `{0}`. Polish has three: 1, 2 to 4, and 5 or more.
- When one English word needs two meanings, the code can say `Done||button`. The part after `||` is never shown.

`dotnet run --project tools/Words` finds texts without words, and GitHub runs it too. It also reads what `known-programs.json` says about each program, sentence by sentence. A program that reaches a PC later, with an update of that list, shows in English until the next version. A text nobody sees, such as the name of a file, goes in `tools/Words/not-shown.txt`.

## Tone

German "du", Spanish "tú", Italian "tu", French "vous", Turkish "siz", and informal Polish without a past tense that shows if the reader is a man or a woman. On the child's own windows French says "tu" and Turkish "sen".

## Still in English

The list of known programs, which is signed and comes from the server, and the reports sent to us.
