# Google アプリ確認（検証）申請のための下書き

申請フォームに貼るための文章です。英語が正文（Google の審査は英語が無難）、
下に日本語訳を付けています。内容はアプリの実態どおりです。

## アプリの説明（App description）

**EN:**
TinyCalendar Widget is a free, open-source Windows desktop widget that shows the
user's own Google Calendar on the desktop and lets the user create, edit, and
delete events. All data is processed locally on the user's PC. The app has no
server of its own and never sends calendar data to the developer or any third
party.

**JA:**
TinyCalendar Widget は、無料・オープンソースの Windows デスクトップ
ウィジェットです。利用者自身の Google カレンダーをデスクトップに表示し、
予定の登録・編集・削除ができます。データはすべて利用者のパソコン内で
処理され、開発者のサーバーは存在せず、カレンダーのデータを開発者や
第三者へ送信することはありません。

## スコープごとの利用目的（Scope justifications）

### https://www.googleapis.com/auth/calendar.events

**EN:**
The app's core purpose is to let users view and manage their own events from
the desktop widget. This scope is used only to list events for display in the
widget, and to create, update, or delete events when the user explicitly does
so in the app's event editor. Event data is stored only in a local cache file
on the user's PC so the widget can show events while offline.

**JA:**
アプリの中心機能が、デスクトップウィジェットから利用者自身の予定を
見て管理することであるため。予定の一覧取得（表示用）と、利用者が
アプリの編集画面で明示的に操作したときの登録・変更・削除にのみ使います。
予定データは、オフライン時にも表示できるよう、利用者のパソコン内の
キャッシュファイルにだけ保存されます。

### https://www.googleapis.com/auth/calendar.calendarlist.readonly

**EN:**
Used to list the calendars belonging to the signed-in account so the user can
choose which calendars to display in the widget, together with each calendar's
name and color. The app does not modify the calendar list.

**JA:**
サインインしたアカウントのカレンダー一覧（名前と色）を取得し、
ウィジェットに表示するカレンダーを利用者が選べるようにするためだけに
使います。カレンダー一覧を変更することはありません。

### https://www.googleapis.com/auth/userinfo.email / openid

**EN:**
Used to identify which Google account is connected and to show that account's
email address in the app's settings screen, so users with multiple accounts
can tell them apart. Nothing else is read from the profile.

**JA:**
連携中のアカウントがどれかを利用者が判別できるよう、設定画面に
メールアドレスを表示するためだけに使います。それ以外のプロフィール
情報は取得しません。

## データの取り扱い（Data handling）

**EN:**
- Access tokens and refresh tokens are stored only on the user's PC,
  encrypted with Windows DPAPI.
- Event data is cached only on the user's PC.
- No analytics, no advertising, no data sale or sharing.
- Privacy policy: https://wellvil.com/tinycalendar-privacy-policy
- Homepage: https://wellvil.com/
- Source code: https://github.com/chika0309/TinyCalendarWidget

**JA:**（同内容）トークンは Windows DPAPI で暗号化して本人のパソコン内にのみ
保存。予定データのキャッシュも本人のパソコン内のみ。解析・広告・
データの販売や共有はなし。
