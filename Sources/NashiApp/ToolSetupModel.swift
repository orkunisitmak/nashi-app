import Foundation
import Combine
import NashiCore

@MainActor final class ToolSetupModel: ObservableObject {
    typealias Install = (ToolGroup, CancellationToken, @escaping @Sendable (Double?, String) -> Void) async throws -> Void
    @Published private(set) var status: ToolSetupStatus
    @Published private(set) var working = false
    @Published private(set) var fraction: Double?
    @Published private(set) var message: String
    /// Groups whose last download failed, in setup order.
    @Published private(set) var failures: [ToolSetupFailure] = []
    private let probe: () -> ToolSetupStatus
    private let installer: Install
    private var task: Task<Void, Never>?
    private var token = CancellationToken()
    var onWorkingChange: (Bool) -> Void = { _ in }
    /// False once Nashi was asked to quit: a download started then would keep it running.
    var canStart: () -> Bool = { true }
    init(probe: @escaping () -> ToolSetupStatus = { ExternalToolSetup.status }, install: @escaping Install = { group, token, report in
        if group == .media { try await ExternalToolSetup.installMedia(token: token, progress: report) }
        else { try await ExternalToolSetup.installOffice(token: token, progress: report) }
    }) {
        self.probe = probe; self.installer = install; let initial = probe(); status = initial
        message = initial.ready ? "Ready. You can go back to your files." : "Download the missing tools to enable all conversions, previews and web downloads. Tools already found on your computer are kept."
    }
    func refresh() {
        guard !working else { return }
        let previous = status; status = probe()
        if status.ready { message = "Ready. You can go back to your files."; failures = [] }
        else if previous.ready || status != previous { message = "Download the missing tools to enable all conversions, previews and web downloads. Tools already found on your computer are kept." }
    }
    func install(_ group: ToolGroup? = nil) {
        guard !working, canStart() else { return }
        refresh()
        let groups = status.missing.filter { group == nil || $0 == group }
        guard !groups.isEmpty else { return }
        working = true; fraction = nil; message = "Starting download…"; token = CancellationToken(); onWorkingChange(true)
        let currentToken = token
        failures = []
        task = Task {
            defer { status = probe(); working = false; onWorkingChange(false); task = nil; NotificationCenter.default.post(name:.toolSetupChanged,object:nil) }
            // A failed group does not stop the other one; each failure is shown under its group's name.
            var failed: [ToolSetupFailure] = []
            for (index, item) in groups.enumerated() {
                do {
                    try currentToken.check(); try Task.checkCancellation()
                    let report: @Sendable (Double?, String) -> Void = { [weak self] value, label in
                        Task { @MainActor in
                            guard let self, self.working, !currentToken.isCancelled else { return }
                            self.fraction = value.map { (Double(index) + $0) / Double(groups.count) }; self.message = label
                        }
                    }
                    try await installer(item, currentToken, report)
                } catch {
                    if currentToken.isCancelled || Task.isCancelled || error is CancellationError {
                        message = "Setup cancelled. Existing tools were kept."; return
                    }
                    failed.append(ToolSetupFailure(group: item, message: error.localizedDescription))
                }
                status = probe()
            }
            failed += probe().missing.filter { group in groups.contains(group) && !failed.contains { $0.group == group } }
                .map { ToolSetupFailure(group: $0, message: "The downloaded tools are incomplete. Please try setup again.") }
            failures = failed
            if failed.isEmpty {
                message = probe().ready ? "Ready. You can go back to your files." : "One tool group is ready. Download the remaining tools to finish setup."
                fraction = 1
            } else { message = "Some tools could not be downloaded. Try again in a few minutes." }
        }
    }
    func cancel() { token.cancel(); task?.cancel() }
}

struct ToolSetupFailure: Equatable {
    let group: ToolGroup
    let message: String
}
