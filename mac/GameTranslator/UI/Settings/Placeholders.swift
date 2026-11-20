// SPDX-License-Identifier: AGPL-3.0-only

import SwiftUI

// Geçici ekranlar: her biri kendi dosyasında gerçek ekranla değiştirilecek.

struct ReadingAreaView: View { var body: some View { PlaceholderView(title: Section.reading.title) } }
struct AppearanceView: View { var body: some View { PlaceholderView(title: Section.appearance.title) } }
struct LanguagesView: View { var body: some View { PlaceholderView(title: Section.languages.title) } }
struct TranslationView: View { var body: some View { PlaceholderView(title: Section.translation.title) } }
struct ConnectionView: View { var body: some View { PlaceholderView(title: Section.connection.title) } }
struct HistoryView: View { var body: some View { PlaceholderView(title: Section.history.title) } }
struct GuideView: View { var body: some View { PlaceholderView(title: Section.guide.title) } }
struct OnboardingView: View { var body: some View { PlaceholderView(title: "Kurulum") } }

struct PlaceholderView: View {
    let title: String
    var body: some View {
        VStack(alignment: .leading) {
            Text(title).font(.csTitle).foregroundStyle(Color.csText)
            Spacer()
        }
        .padding(Theme.space("xl"))
    }
}
