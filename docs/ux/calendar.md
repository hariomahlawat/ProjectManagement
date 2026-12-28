# Calendar: how the page looks and why

The Calendar (`/Calendar`) is drawn by FullCalendar 6 from `wwwroot/lib/fullcalendar`, set up in
`wwwroot/js/calendar.js` and styled in `wwwroot/css/calendar.css`. This page records the look
agreed with the owner in December 2026 (PRs #3538, #3539 and the two that follow them) so a later
change does not undo it by accident. It covers the look only. The event API is in `Program.cs`.

## The four views

| View | Desktop and tablet | Phone (under 576px) |
| --- | --- | --- |
| Month | Chips: time above, up to two title lines, two chips a day, then "+n more" | A dot per event (up to three), and the tapped day's events listed under the grid |
| Week | Hour grid | A list by day (`listWeek`), because seven columns cannot hold a title |
| Day | Hour grid | Hour grid |
| List | The month as a list by day | The same, without the category tag |

A phone opens on List. Only a real change of width moves the view (Week to the week list and
back); someone reading List on a desktop stays in it.

## Rules that keep it readable

- **Week and Day event boxes:** the time on top, then the title wrapped inside the box, then the
  place when there is room. Nothing may spill into the next day's column. A half-hour event is
  one line (`eventShortHeight: 44`); in a narrow column the title wins and the time is left to
  the tooltip.
- **Category classes come from `eventClassNames`.** FullCalendar rewrites an event's class list
  when it finds the event is short, so classes added only in `eventDidMount` are lost and the
  event shows in the default blue.
- **Hours:** Week and Day show 08:00 to 18:00. Events outside that are not hidden: a line above
  or below the grid says how many there are and opens the grid as far as they need.
- **List:** day headings are plain text with the weekday first and today marked. The dot and the
  tag take the category's colour; the place sits under the title. An empty period says so and
  offers New event to people who may add one. The message does not name the month, because
  FullCalendar keeps that content when moving between two empty months.
- **Holidays** are tinted days with a badge in Month, Week and Day, and rows of their own in
  List. The phone month names the holiday in the day list.
- **Phones:** every control on the page and in its two panels is at least 44px to tap.
- **Text** is never under 12px.

## Not covered here

The editor panel, the details panel, drag and drop, and the recovery page for deleted events
were not part of this pass.
