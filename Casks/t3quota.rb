cask "t3quota" do
  version "1.0.0"
  sha256 "6a9929639c5d2d024b6868ac428f957a632e734e9d323d76d95dcd02b16503de"

  url "https://github.com/YasirKhan36/t3quota/releases/download/v#{version}/t3quota-v#{version}-macos-universal.zip"
  name "t3quota"
  desc "Menu-bar quota monitor for T3 Code"
  homepage "https://github.com/YasirKhan36/t3quota"

  depends_on macos: ">= :sonoma"

  app "t3quota.app"

  uninstall quit: "local.t3quota"

  zap trash: [
    "~/Library/Preferences/local.t3quota.plist",
  ]
end
