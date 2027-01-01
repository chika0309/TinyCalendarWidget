namespace CalendarWidget;

/// <summary>
/// アプリ同梱の OAuth クライアント。
/// 配布ビルドではビルド時に実際の値へ差し替える（このファイルの値は空のまま
/// リポジトリに置く）。設定画面で利用者自身のクライアントが入力されている
/// 場合は、そちらが優先される。
/// デスクトップアプリのクライアントシークレットは、Google の想定でも
/// アプリ内に埋め込む前提のもの（機密を保持できない種別）。
/// </summary>
internal static class DefaultOAuth
{
    internal static string ClientId => "";
    internal static string ClientSecret => "";
}
