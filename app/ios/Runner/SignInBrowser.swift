import AuthenticationServices
import Flutter
import UIKit

/// Single sign-on in the system's own sign-in sheet, which the app cannot look into.
final class SignInBrowser: NSObject, ASWebAuthenticationPresentationContextProviding {
  private var session: ASWebAuthenticationSession?

  func handle(_ call: FlutterMethodCall, result: @escaping FlutterResult) {
    switch call.method {
    case "cancel":
      session?.cancel()
      result(nil)
    case "open":
      guard let text = call.arguments as? String, let url = URL(string: text) else { return result(FlutterMethodNotImplemented) }
      session?.cancel()
      let next = ASWebAuthenticationSession(url: url, callbackURLScheme: "com.repasscloud.custodia") { back, _ in
        result(back?.absoluteString)  // nil when the user closes the sheet
      }
      next.presentationContextProvider = self
      session = next
      // When it cannot start, the closure above is not called.
      if !next.start() { result(FlutterError(code: "browser", message: nil, details: nil)) }
    default:
      result(FlutterMethodNotImplemented)
    }
  }

  func presentationAnchor(for session: ASWebAuthenticationSession) -> ASPresentationAnchor {
    let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
    return scenes.flatMap(\.windows).first(where: \.isKeyWindow) ?? ASPresentationAnchor()
  }
}
